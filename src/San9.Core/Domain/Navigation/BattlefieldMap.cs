using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public enum TravelMode { Land, Water }
public enum NavigationArrival { Point, Range, Region }

// A command resolves its geometry and approach once, before either estimating or moving.
internal readonly record struct NavigationGoal(MapOccupancy Target, NavigationArrival Arrival,
    int MaximumRange = 1, Func<WorldPosition, int>? Range = null, bool RectangularReach = false,
    bool Attack = false, bool MovingTarget = false, bool RequireClearance = false)
{
    public static NavigationGoal Point(WorldPosition position) => new(new(position, new(1, 1)), NavigationArrival.Point);

    public bool StopAt(WorldPosition p, Func<WorldPosition, bool> arrived) =>
        Attack ? Range is not null && arrived(p) && Range(p) > 1 : arrived(p);
}

public sealed record TerrainPassage(int Id, int? LandCost, int? WaterCost)
{
    [JsonRequired] public bool IsWater { get; init; }
    [JsonRequired] public bool StopsRockfall { get; init; }
}

public readonly record struct Footprint(int Width, int Height)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Width > 0 && Height > 0;
}

public enum NavigationAvoidance { None, Friendly, Hostile, Facility }

public readonly record struct MapOccupancy(WorldPosition Position, Footprint Footprint)
{
    public MapObjectReference? Object { get; init; }
    public bool Hard { get; init; } = true;
    internal bool SharesDestination { get; init; }
    internal int FireRange { get; init; }
    public NavigationAvoidance Avoidance { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public long Left => (long)Position.X - Footprint.Width / 2;
    [System.Text.Json.Serialization.JsonIgnore] public long Top => (long)Position.Y - Footprint.Height / 2;
    [System.Text.Json.Serialization.JsonIgnore] public long Right => Left + Footprint.Width;
    [System.Text.Json.Serialization.JsonIgnore] public long Bottom => Top + Footprint.Height;
    public IEnumerable<WorldPosition> Entrances(Footprint footprint)
    {
        var area = this;
        for (int x = (int)area.Left - (footprint.Width - 1) / 2; x < area.Right + footprint.Width / 2; x++)
            yield return new(x, (int)area.Top - (footprint.Height + 1) / 2);
        for (int y = (int)area.Top - (footprint.Height - 1) / 2; y < area.Bottom + footprint.Height / 2; y++)
            yield return new((int)area.Right + footprint.Width / 2, y);
        for (int x = (int)area.Left - (footprint.Width - 1) / 2; x < area.Right + footprint.Width / 2; x++)
            yield return new(x, (int)area.Bottom + footprint.Height / 2);
        for (int y = (int)area.Top - (footprint.Height - 1) / 2; y < area.Bottom + footprint.Height / 2; y++)
            yield return new((int)area.Left - (footprint.Width + 1) / 2, y);
    }
    internal long Area => (long)Footprint.Width * Footprint.Height;
    internal bool Touches(MapOccupancy other) => IntersectsExpanded(other, 1) && !Overlaps(other);
    internal long OverlapArea(MapOccupancy other) =>
        Math.Max(0, Math.Min(Right, other.Right) - Math.Max(Left, other.Left)) *
        Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top));

    public bool Overlaps(MapOccupancy other) =>
        Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    // Existing contact may be one step deep. During pursuit it may only stay level or decrease.
    internal bool ExceedsContactLimit(MapOccupancy target, MapOccupancy? previous = null)
    {
        if (!Overlaps(target)) return false;
        long limit = previous?.PenetrationDepth(target) ?? 1;
        return Position == target.Position || PenetrationDepth(target) > limit;
    }

    // Minimum axis displacement to separate the footprints, including full containment.
    private long PenetrationDepth(MapOccupancy other) =>
        Math.Max(0, Math.Min(Math.Min(Right - other.Left, other.Right - Left),
            Math.Min(Bottom - other.Top, other.Bottom - Top)));

    public bool Contains(WorldPosition point) =>
        point.X >= Left && point.X < Right && point.Y >= Top && point.Y < Bottom;
    /// <summary>Outward-quantized map cells occupied by this rectangle, independent of the moving body's size.</summary>
    public MapOccupancy CoveringCells()
    {
        const int scale = MapCoordinates.UnitsPerCell;
        static long AlignDown(long value) => value - (value % scale + scale) % scale;
        long left = AlignDown(Left), top = AlignDown(Top);
        long right = AlignDown(Right + scale - 1), bottom = AlignDown(Bottom + scale - 1);
        return new(new(checked((int)(left + (right - left) / 2)), checked((int)(top + (bottom - top) / 2))),
            new(checked((int)(right - left)), checked((int)(bottom - top))));
    }
    public bool IntersectsExpanded(MapOccupancy other, int range)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(range);
        return Left - range < other.Right && other.Left < Right + range &&
            Top - range < other.Bottom && other.Top < Bottom + range;
    }
    public long DistanceTo(MapOccupancy other) =>
        Math.Max(0, Math.Max(other.Left - Right + 1, Left - other.Right + 1)) +
        Math.Max(0, Math.Max(other.Top - Bottom + 1, Top - other.Bottom + 1));
}

public sealed record MovementRoute(bool Reachable, ImmutableArray<WorldPosition> Steps, long Cost)
{
    internal RouteTerrainCost TerrainCost { get; init; }
    public MovementRoute ForTravel(BattlefieldMap map)
    {
        long cost = map.Reweight(TerrainCost);
        return cost == Cost ? this : this with { Cost = cost };
    }
}
public sealed record DailyMovement(WorldPosition Position, bool Reachable, bool Arrived, int Spent);
public enum RouteReachability { Reachable, Unreachable, Incomplete }
public readonly record struct RouteTerrainCost(long Land, long Water)
{
    public static RouteTerrainCost operator +(RouteTerrainCost a, RouteTerrainCost b) => new(a.Land + b.Land, a.Water + b.Water);
    public static RouteTerrainCost operator *(RouteTerrainCost a, int count) => new(a.Land * count, a.Water * count);
}
public readonly record struct RouteCostEstimate(RouteReachability Status, long Cost = 0)
{
    public ImmutableArray<MapCell> Cells { get; init; } = [];
    public RouteTerrainCost TerrainCost { get; init; }
}

/// <summary>Immutable domain topology. Neither textures nor source-format identities determine passage.</summary>
public sealed partial class BattlefieldMap
{
    private readonly (TerrainPassage Terrain, bool Blocked)[] cells;
    private readonly ImmutableDictionary<int, TerrainPassage> terrains;
    private readonly TravelTopology? travel;
    private readonly BattlefieldMap? sourceMap;
    private readonly (int Minimum, int Maximum) landCosts, waterCosts;
    private readonly ConcurrentDictionary<TravelTopology, BattlefieldMap> travelMaps = new();
    private readonly ConcurrentDictionary<TravelMode, int[]> planningCosts = new();

    internal int MinimumPlanningCost(TravelMode mode) => sourceMap is null ? MinimumStepCost(mode) :
        Math.Min(sourceMap.landCosts.Minimum, sourceMap.waterCosts.Minimum);

    internal ReadOnlySpan<int> PlanningCosts(TravelMode mode)
    {
        var template = planningCosts.GetOrAdd(mode, m => Enumerable.Range(0, cells.Length).Select(i =>
        {
            if (cells[i].Blocked) return 0;
            var terrain = cells[i].Terrain;
            return (travel is null ? m == TravelMode.Land ? terrain.LandCost : terrain.WaterCost
                : terrain.IsWater ? terrain.WaterCost : terrain.LandCost) ?? 0;
        }).ToArray());
        return template;
    }
    private BattlefieldMap(BattlefieldMap source, TravelTopology profile)
    {
        Width = source.Width; Height = source.Height; FineWidth = source.FineWidth; FineHeight = source.FineHeight;
        cells = source.cells; terrains = source.terrains;
        travel = profile;
        sourceMap = source;
        landCosts = waterCosts = CostBounds(TravelMode.Land);
    }

    internal BattlefieldMap ForTravel(FormationRule land, FormationRule naval, int budget) =>
        travelMaps.GetOrAdd(new(land.Footprint, naval.Footprint, budget / land.MovementBudget, budget / naval.MovementBudget),
            profile => new(this, profile));

    /// <summary>Only passage permissions enter coarse geometry. Measure on the actual travel map.</summary>
    public BattlefieldMap PlanningMap() => sourceMap is null ? this : sourceMap.travelMaps.GetOrAdd(
        new(new(1, 1), new(1, 1), 1, 1), p => new(sourceMap, p));

    internal (Footprint Land, Footprint Water) Shapes(Footprint fallback) =>
        travel is { } t ? (t.LandShape, t.WaterShape) : (fallback, fallback);

    public long Reweight(RouteTerrainCost cost)
    {
        int land = travel?.LandScale ?? 1, water = travel?.WaterScale ?? 1;
        long total = checked(cost.Land * land + cost.Water * water);
        return total;
    }

    internal RouteTerrainCost PassageComponents(WorldPosition position, TravelMode mode)
    {
        int index = position.Y / MapCoordinates.UnitsPerCell * Width + position.X / MapCoordinates.UnitsPerCell;
        int value = CellPassageCost(index, mode, ignoreBlocked: true)!.Value;
        bool water = travel is null ? mode == TravelMode.Water : cells[index].Terrain.IsWater;
        int scale = travel is null ? 1 : water ? travel.Value.WaterScale : travel.Value.LandScale;
        return water ? new(0, value / scale) : new(value / scale, 0);
    }
    internal IEnumerable<WorldPosition> Entrances(MapOccupancy place, Footprint fallback) =>
        (travel is not { } profile ? new[] { fallback } : new[] { profile.LandShape, profile.WaterShape })
            .Distinct().SelectMany(shape => place.Entrances(shape).Where(p => p.X >= 0 && p.Y >= 0 && p.X < FineWidth && p.Y < FineHeight && ShapeAt(p, fallback) == shape)).Distinct();

    internal Footprint ShapeAt(WorldPosition position, Footprint fallback) =>
        travel is not { } profile ? fallback : IsWater(position) ? profile.WaterShape : profile.LandShape;

    public BattlefieldMap(int width, int height, IEnumerable<int> terrainIds, IEnumerable<TerrainPassage> terrainRules,
        IEnumerable<MapCell>? blockedCells = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        FineWidth = checked(width * MapCoordinates.UnitsPerCell);
        FineHeight = checked(height * MapCoordinates.UnitsPerCell);
        var ids = terrainIds.ToArray();
        terrains = terrainRules.ToImmutableDictionary(t => t.Id);
        var blocked = (blockedCells ?? []).ToHashSet();
        if (ids.Length != checked(width * height) || terrains.Values.Any(t =>
                t.Id < 0 || t.LandCost is <= 0 || t.WaterCost is <= 0) || ids.Any(id => !terrains.ContainsKey(id)) ||
            blocked.Any(c => c.X < 0 || c.Y < 0 || c.X >= width || c.Y >= height))
            throw new ArgumentException("Invalid battlefield terrain catalog or cell references.");
        cells = ids.Select((id, index) => (terrains[id], blocked.Contains(new(index % width, index / width)))).ToArray();
        landCosts = CostBounds(TravelMode.Land);
        waterCosts = CostBounds(TravelMode.Water);
    }

    internal int MaximumStepCost(TravelMode mode) => (mode == TravelMode.Land ? landCosts : waterCosts).Maximum;

    // Terrain and travel scaling are immutable. Bounds belong to topology construction, not every search/day.
    private (int Minimum, int Maximum) CostBounds(TravelMode mode)
    {
        int minimum = int.MaxValue, maximum = 1;
        bool passable = false;
        foreach (var terrain in terrains.Values)
        {
            int? cost = travel is not { } profile ? (mode == TravelMode.Land ? terrain.LandCost : terrain.WaterCost) :
                checked(terrain.IsWater ? terrain.WaterCost * profile.WaterScale : terrain.LandCost * profile.LandScale);
            if (cost is not int value) continue;
            passable = true;
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }
        return (passable ? minimum : 0, maximum);
    }

    public int Width { get; }
    public int Height { get; }
    public int FineWidth { get; }
    public int FineHeight { get; }
    /// <summary>Target geometry defines arrival; only the supplied world occupancy determines object collision.</summary>
    public NavigationStep Navigate(WorldPosition start, MapOccupancy target, NavigationArrival arrival, Footprint footprint,
        TravelMode mode, IReadOnlyList<MapOccupancy> occupancy, int budget,
        int maximumRange = 1, Func<WorldPosition, int>? range = null, bool rectangularReach = false,
        NavigationWorkBudget? work = null, NavigationLookahead? lookahead = null, bool movingTarget = false,
        ulong randomSeed = 0, bool continueApproach = false, int mobility = 20, MapOccupancy? excluded = null,
        bool requireTargetClearance = false)
        => Navigate(start, new(target, arrival, maximumRange, range, rectangularReach, continueApproach,
            movingTarget, requireTargetClearance), footprint, mode, occupancy, budget, work, lookahead, randomSeed, mobility, excluded);

    internal NavigationStep Navigate(WorldPosition start, NavigationGoal goal, Footprint footprint, TravelMode mode,
        IReadOnlyList<MapOccupancy> occupancy, int budget, NavigationWorkBudget? work, NavigationLookahead? lookahead,
        ulong randomSeed, int mobility, MapOccupancy? excluded = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(goal.MaximumRange);
        if (!footprint.IsValid || !Enum.IsDefined(mode)) throw new ArgumentException("Invalid movement shape or mode.");
        if (!Contains(start) || !Contains(goal.Target.Position))
            return new(start, 0, NavigationStatus.Unreachable);
        using var search = BattlefieldPathSearch.Rent(this);
        return search.Daily(start, goal, footprint, mode, occupancy, budget, ArrivalTest(goal, footprint, occupancy),
            work, lookahead, randomSeed, mobility, excluded);
    }

    internal int MinimumStepCost(TravelMode mode) => (mode == TravelMode.Land ? landCosts : waterCosts).Minimum;

    public bool IsWater(WorldPosition position)
    {
        var cell = MapCoordinates.Cell(position);
        return position.X >= 0 && position.Y >= 0 && cell.X < Width && cell.Y < Height && cells[cell.Y * Width + cell.X].Terrain.IsWater;
    }
    internal bool StopsRockfall(MapCell cell) => cells[cell.Y * Width + cell.X].Terrain.StopsRockfall;

    public DailyMovement Advance(WorldPosition start, WorldPosition destination, Footprint footprint,
        TravelMode mode, IEnumerable<MapOccupancy> occupied, int budget) =>
        AdvanceOnce(start, new(destination, new(1, 1)), NavigationArrival.Point, footprint, mode, occupied, budget);

    public DailyMovement AdvanceIntoRange(WorldPosition start, MapOccupancy target, Footprint footprint,
        TravelMode mode, IEnumerable<MapOccupancy> occupied, int budget, int range) =>
        AdvanceOnce(start, target, NavigationArrival.Range, footprint, mode, occupied, budget, range);

    /// <param name="maximumRange">Optional upper bound for skipping exact range checks outside the target area.</param>
    public DailyMovement AdvanceIntoRange(WorldPosition start, MapOccupancy target, Footprint footprint,
        TravelMode mode, IEnumerable<MapOccupancy> occupied, int budget, Func<WorldPosition, int> range, bool rectangularReach = false, int? maximumRange = null)
    {
        ArgumentNullException.ThrowIfNull(range);
        return AdvanceOnce(start, target, NavigationArrival.Range, footprint, mode, occupied, budget,
            maximumRange ?? int.MaxValue, range, rectangularReach);
    }

    private DailyMovement AdvanceOnce(WorldPosition start, MapOccupancy target, NavigationArrival arrival, Footprint footprint,
        TravelMode mode, IEnumerable<MapOccupancy> occupied, int budget, int maximumRange = 1,
        Func<WorldPosition, int>? range = null, bool rectangularReach = false)
    {
        var step = Navigate(start, target, arrival, footprint, mode, occupied.ToArray(), budget,
            maximumRange, range, rectangularReach, mobility: Math.Max(1, budget / 5));
        return new(step.Position, step.Status != NavigationStatus.Unreachable, step.Arrived, step.Spent);
    }

    /// <summary>Bounded full reachability; budget exhaustion is never evidence of an unreachable target.</summary>
    public RouteReachability ReachabilityIntoRange(WorldPosition start, MapOccupancy target, Footprint footprint,
        TravelMode mode, IEnumerable<MapOccupancy> occupied, NavigationWorkBudget work, int maximumRange,
        Func<WorldPosition, int>? range = null, bool rectangularReach = false)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumRange);
        if (work.Exhausted) return RouteReachability.Incomplete;
        var occupancy = occupied.ToArray();
        var goal = new NavigationGoal(target, NavigationArrival.Range, maximumRange, range, rectangularReach);
        using var search = BattlefieldPathSearch.Rent(this);
        return search.Reachable(start, mode, occupancy, ArrivalTest(goal, footprint, occupancy), work, target);
    }

    internal Func<WorldPosition, bool> ArrivalTest(NavigationGoal goal, Footprint footprint, IReadOnlyList<MapOccupancy> occupancy)
    {
        var target = goal.Target;
        if (goal.Arrival == NavigationArrival.Point) return p => p == target.Position;
        if (goal.Arrival == NavigationArrival.Region) return target.CoveringCells().Contains;
        if (goal.Arrival != NavigationArrival.Range) throw new ArgumentOutOfRangeException(nameof(goal));

        bool allowOverlap = !goal.RequireClearance;
        for (int i = 0; allowOverlap && i < occupancy.Count; i++)
        {
            var obj = occupancy[i];
            if (obj.Hard && obj.Position == target.Position && obj.Footprint == target.Footprint) allowOverlap = false;
        }
        return p =>
        {
            if (!new MapOccupancy(p, footprint).IntersectsExpanded(target, goal.MaximumRange)) return false;
            var area = new MapOccupancy(p, ShapeAt(p, footprint));
            if (area.Overlaps(target)) return allowOverlap;
            int reach = goal.Range?.Invoke(p) ?? goal.MaximumRange;
            return reach > 0 && (goal.RectangularReach ? area.IntersectsExpanded(target, reach) : area.DistanceTo(target) <= reach);
        };
    }

    public int? PassageCost(WorldPosition position, Footprint footprint, TravelMode mode,
        IReadOnlyList<MapOccupancy> occupancy)
    {
        if (!footprint.IsValid || !Enum.IsDefined(mode)) throw new ArgumentException("Invalid movement shape or mode.");
        var area = new MapOccupancy(position, ShapeAt(position, footprint));
        foreach (var other in occupancy)
            if (other.Hard && area.Overlaps(other)) return null;
        return StaticPassageCost(position, mode);
    }

    internal int? StaticPassageCost(WorldPosition position, TravelMode mode)
    {
        if (!Contains(position)) return null;
        // Centers stay on the map; bodies may overhang its edge as soldier counts change.
        // Full rectangles still determine object collision.
        return CoarsePassageCost(position, mode);
    }

    internal int? EndpointPassageCost(WorldPosition position, TravelMode mode)
    {
        if (!Contains(position)) return null;
        return TerrainPassageCost(position, mode);
    }

    internal bool Contains(WorldPosition position) =>
        position.X >= 0 && position.Y >= 0 && position.X < FineWidth && position.Y < FineHeight;

    internal int? TerrainPassageCost(WorldPosition position, TravelMode mode) =>
        CellPassageCost(position.Y / MapCoordinates.UnitsPerCell * Width + position.X / MapCoordinates.UnitsPerCell, mode, ignoreBlocked: true);

    internal int? CoarsePassageCost(WorldPosition position, TravelMode mode) =>
        CellPassageCost(position.Y / MapCoordinates.UnitsPerCell * Width + position.X / MapCoordinates.UnitsPerCell, mode);

    private int? CellPassageCost(int index, TravelMode mode, bool ignoreBlocked = false)
    {
        var cell = cells[index];
        if (cell.Blocked && !ignoreBlocked) return null;
        var terrain = cell.Terrain;
        int? step = travel is null ? (mode == TravelMode.Land ? terrain.LandCost : terrain.WaterCost) :
            terrain.IsWater ? terrain.WaterCost : terrain.LandCost;
        if (step is int raw && travel is { } profile)
            step = checked(raw * (terrain.IsWater ? profile.WaterScale : profile.LandScale));
        return step;
    }

    public MovementRoute FindRoute(WorldPosition start, WorldPosition destination, Footprint footprint,
        TravelMode mode, IEnumerable<MapOccupancy> occupied)
    {
        if (!footprint.IsValid || !Enum.IsDefined(mode)) throw new ArgumentException("Invalid movement shape or mode.");
        var occupancy = occupied.ToArray();
        return PresentationRoute(start, new(destination, new(1, 1)), mode, occupancy);
    }

    /// <summary>Strategic coarse route estimate. Avoidance selects the route but does not add travel time.
    /// Interior cell samples do not guarantee passage for the moving footprint.</summary>
    public RouteCostEstimate EstimateTravelCost(WorldPosition start, MapOccupancy target, Footprint footprint,
        TravelMode mode, IReadOnlyList<MapOccupancy> occupied, NavigationWorkBudget work,
        NavigationArrival arrival = NavigationArrival.Range, int range = 1, bool rectangularReach = false, bool includeCells = false, MapOccupancy? excluded = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(range);
        if (work.Exhausted) return new(RouteReachability.Incomplete);
        var goal = new NavigationGoal(target, arrival, range, RectangularReach: rectangularReach);
        if (!Contains(start) || !Contains(target.Position)) return new(RouteReachability.Unreachable);
        var arrived = ArrivalTest(goal, footprint, occupied);
        if (arrived(start)) return new(RouteReachability.Reachable) { Cells = includeCells ? [MapCoordinates.Cell(start)] : [] };
        using var search = BattlefieldPathSearch.Rent(this);
        var cells = search.FindCells(start, target, mode, occupied, work, excluded);
        if (work.Exhausted) return new(RouteReachability.Incomplete);
        var result = Measure(cells, start, target, mode, goal.Arrival == NavigationArrival.Region ? arrived : null);
        return includeCells ? result : result with { Cells = [] };
    }

    /// <summary>One bounded path-cost search for planning, without materializing or replaying daily steps.</summary>
    public RouteCostEstimate EstimateRouteCost(WorldPosition start, MapOccupancy target, Footprint footprint,
        TravelMode mode, IReadOnlyList<MapOccupancy> occupied, NavigationWorkBudget work,
        NavigationArrival arrival = NavigationArrival.Range, int range = 1, bool rectangularReach = false) =>
        EstimateTravelCost(start, target, footprint, mode, occupied, work, arrival, range, rectangularReach);

    private MovementRoute PresentationRoute(WorldPosition start, MapOccupancy target, TravelMode mode,
        IReadOnlyList<MapOccupancy> objects)
    {
        using var search = BattlefieldPathSearch.Rent(this);
        var cells = search.FindCells(start, target, mode, objects);
        var route = Measure(cells, start, target, mode);
        return new(!cells.IsEmpty, cells.Select(MapCoordinates.Center).ToImmutableArray(), route.Cost)
            { TerrainCost = route.TerrainCost };
    }

    /// <summary>Coarse presentation route toward the target; final approach is resolved by daily navigation.</summary>
    public MovementRoute FindRouteIntoRange(WorldPosition start, MapOccupancy target, Footprint footprint,
        TravelMode mode, IEnumerable<MapOccupancy> occupied, int range = 1)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(range);
        return PresentationRoute(start, target, mode, occupied.ToArray());
    }

    private readonly record struct TravelTopology(Footprint LandShape, Footprint WaterShape, int LandScale, int WaterScale);
}
