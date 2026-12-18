using System.Collections.Immutable;

namespace San9.Core.Domain;

/// <summary>Reverse coarse cost field, bounded fine cost field, then authoritative footprint collision.</summary>
internal sealed partial class BattlefieldPathSearch : IDisposable
{
    private const int FineBaseCost = 5;
    [ThreadStatic] private static BattlefieldPathSearch? available;
    private BattlefieldMap map = null!;
    private int[] costs = [], fineCosts = [];
    private long[] distance = [], fineDistance = [];
    private readonly PriorityQueue<int, (long Cost, int Node)> queue = new();
    private readonly List<int> route = [];
    private long expanded;
    private int[] generations = [];
    private int generation;
    private readonly List<MapOccupancy> nearbyHard = [];
    private readonly List<MapOccupancy> nearbyAllies = [];

    internal static BattlefieldPathSearch Rent(BattlefieldMap map)
    {
        var search = available ?? new(); available = null; search.map = map; return search;
    }
    public void Dispose()
    {
        map = null!; queue.Clear(); route.Clear(); nearbyHard.Clear(); nearbyAllies.Clear();
        if (available is null || available.costs.Length < costs.Length) available = this;
    }

    private void Allocate(int count, bool fine)
    {
        if (fine ? fineCosts.Length >= count : costs.Length >= count) return;
        if (fine) { fineCosts = new int[count]; fineDistance = new long[count]; }
        else { costs = new int[count]; distance = new long[count]; generations = new int[count]; }
        if (PathSearchDiagnostics.Current is { } d) { d.WorkspaceGrowths++; d.WorkspaceNodes = costs.Length + fineCosts.Length; }
    }

    private bool Solve(int[] weights, long[] values, int width, int height, int start, int end, NavigationWorkBudget? work, bool fine,
        int minimum, Func<int, bool>? isGoal = null, ReadOnlySpan<int> terrain = default, Corridor corridor = default)
    {
        int count = checked(width * height);
        if (weights[start] <= 0) return false;
        // Reverse A*. A relaxed center may be an intermediate cell when routing to a set of goals.
        if (isGoal is not null && weights[end] > 0) minimum = Math.Min(minimum, weights[end]);
        int sx = start % width, sy = start / width;
        int discount = minimum - Math.Min(minimum, weights[start]);
        long Heuristic(int node) => Math.Max(0L,
            (long)minimum * (Math.Abs(sx - node % width) + Math.Abs(sy - node / width)) - discount);
        if (fine) Array.Fill(values, long.MaxValue, 0, count);
        queue.Clear();
        if (isGoal is null)
        {
            if (weights[end] <= 0) return false;
            values[end] = 0; queue.Enqueue(end, (Heuristic(end), end));
        }
        else
            for (int node = 0; node < count; node++)
                if (weights[node] > 0 && isGoal(node))
                { values[node] = 0; queue.Enqueue(node, (Heuristic(node), node)); }
        Span<int> neighbors = stackalloc int[4];
        while (queue.TryDequeue(out int node, out var priority))
        {
            if (priority.Cost != values[node] + Heuristic(node)) continue;
            if (work is not null && !work.TryExpand()) return false;
            expanded++;
            if (PathSearchDiagnostics.Current is { } d) { d.Expanded++; if (fine) d.EndpointExpanded++; }
            if (node == start) return true;
            int n = Neighbors(node, width, height, neighbors);
            for (int i = 0; i < n; i++)
            {
                int next = neighbors[i];
                if (!fine)
                {
                    Prepare(next, terrain);
                    if (values[next] == long.MaxValue && weights[next] > 1 && (weights[next] != 251 || terrain[next] == 251))
                        weights[next] = corridor.Apply(next % width, next / width, weights[next]);
                }
                if (weights[next] <= 0) continue;
                long value = values[node] + weights[next];
                if (value >= values[next]) continue;
                values[next] = value;
                queue.Enqueue(next, (value + Heuristic(next), next == start ? int.MaxValue : next));
            }
        }
        return false;
    }

    // Stable cardinal order is part of the sequential equal-cost replacement rule.
    private static int Neighbors(int node, int width, int height, Span<int> result)
    {
        int x = node % width, y = node / width, n = 0;
        if (y > 0) result[n++] = node - width;
        if (x > 0) result[n++] = node - 1;
        if (y + 1 < height) result[n++] = node + width;
        if (x + 1 < width) result[n++] = node + 1;
        return n;
    }

    // Only materialize cells touched by an overlay or by the search. Never retain the map template.
    private void Prepare(int index, ReadOnlySpan<int> terrain)
    {
        if (generations[index] == generation) return;
        generations[index] = generation;
        costs[index] = terrain[index];
        distance[index] = long.MaxValue;
    }

    private readonly record struct Corridor(MapCell Start, MapCell End, long Dx, long Dy, double Length)
    {
        public int Apply(int x, int y, int cost)
        {
            if (Length == 0 || x < Math.Min(Start.X, End.X) - 5 || x > Math.Max(Start.X, End.X) + 5 ||
                y < Math.Min(Start.Y, End.Y) - 5 || y > Math.Max(Start.Y, End.Y) + 5) return cost;
            int discount = 5 - (int)(Math.Abs(Dx * (y - Start.Y) - Dy * (x - Start.X)) / Length);
            return discount > 0 ? Math.Max(1, cost - discount) : cost;
        }
    }

    private bool Coarse(WorldPosition start, WorldPosition end, MapOccupancy sourceArea, MapOccupancy endpoint, TravelMode mode, IReadOnlyList<MapOccupancy> objects, NavigationWorkBudget? work, MapOccupancy? excluded = null)
    {
        route.Clear(); expanded = 0;
        if (PathSearchDiagnostics.Current is { } d) d.Queries++;
        if (!Inside(start) || !Inside(end)) return false;
        int width = map.Width, height = map.Height, count = checked(width * height);
        Allocate(count, false);
        var a = MapCoordinates.Cell(start); var b = MapCoordinates.Cell(end);
        // Immutable terrain templates are shared; only this request's object costs and line corridor are mutable.
        if (generation == int.MaxValue) { Array.Clear(generations); generation = 0; }
        generation++;
        var terrain = map.PlanningCosts(mode);
        foreach (var obj in objects)
        {
            if (obj.Avoidance is NavigationAvoidance.Friendly or NavigationAvoidance.Hostile)
            {
                if (!Inside(obj.Position) || obj.Avoidance == NavigationAvoidance.Friendly &&
                    (obj.Overlaps(sourceArea) || obj.SharesDestination)) continue;
                int index = obj.Position.Y / 5 * width + obj.Position.X / 5;
                Prepare(index, terrain);
                if (costs[index] > 0) costs[index] = Math.Min(250, costs[index] + (obj.Avoidance == NavigationAvoidance.Friendly ? 5 : 40));
            }
            else if (obj.Hard || obj.Avoidance == NavigationAvoidance.Facility)
            {
                int left = (int)Math.Max(0, obj.Left) / 5, right = (int)Math.Min(map.FineWidth - 1, obj.Right - 1) / 5;
                int top = (int)Math.Max(0, obj.Top) / 5, bottom = (int)Math.Min(map.FineHeight - 1, obj.Bottom - 1) / 5;
                for (int y = top; y <= bottom; y++) for (int x = left; x <= right; x++)
                {
                    int index = y * width + x;
                    Prepare(index, terrain);
                    if (costs[index] > 0) costs[index] = Math.Min(250, costs[index] + 50);
                }
            }
        }
        long dx = b.X - a.X, dy = b.Y - a.Y;
        double length = Math.Sqrt(dx * dx + dy * dy);
        int source = a.Y * width + a.X, target = b.Y * width + b.X;
        if (excluded is { } barrier) CoarseArea(barrier, terrain, true);
        Relax(sourceArea, source, terrain);
        Relax(endpoint, target, terrain);
        void Relax(MapOccupancy area, int selected, ReadOnlySpan<int> template)
        {
            Prepare(selected, template);
            if (costs[selected] == 0) costs[selected] = 1;
            CoarseArea(area, template, false);
        }
        void CoarseArea(MapOccupancy area, ReadOnlySpan<int> template, bool block)
        {
            int x0 = (int)Math.Max(0, area.Left) / 5, y0 = (int)Math.Max(0, area.Top) / 5;
            int x1 = (int)Math.Min(map.FineWidth - 1, area.Right - 1) / 5;
            int y1 = (int)Math.Min(map.FineHeight - 1, area.Bottom - 1) / 5;
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                int index = y * width + x;
                Prepare(index, template);
                if (block) costs[index] = 0;
                else if (costs[index] == 0) costs[index] = 251;
            }
        }
        // Planning uses unscaled terrain. The corridor can remove up to five, and
        // object penalties saturate at 250 even on custom maps with larger costs.
        int minimum = Math.Max(1, Math.Min(map.MinimumPlanningCost(mode), 250) - 5);
        bool found = Solve(costs, distance, width, height, source, target, work, false, minimum: minimum,
            terrain: terrain, corridor: new(a, b, dx, dy, length));
        if (found)
        {
            int node = source; route.Add(node);
            Span<int> neighbors = stackalloc int[4];
            while (node != target)
            {
                int n = Neighbors(node, width, height, neighbors), best = -1;
                long successorCost = distance[node] - costs[node], line = long.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    int next = neighbors[i];
                    if (generations[next] != generation || distance[next] != successorCost) continue;
                    long deviation = Math.Abs(dx * (next / width - a.Y) - dy * (next % width - a.X));
                    if (deviation < line) { best = next; line = deviation; }
                }
                if (best < 0) { route.Clear(); found = false; break; }
                route.Add(best); node = best;
            }
        }
        if (PathSearchDiagnostics.Current is { } diagnostics) diagnostics.MaximumExpanded = Math.Max(diagnostics.MaximumExpanded, expanded);
        return found;
    }

    private static MapOccupancy ResolveEndpoint(MapOccupancy target, IReadOnlyList<MapOccupancy> objects) =>
        target.Footprint == new Footprint(1, 1) ? Endpoint(target.Position, objects) : target;

    private static MapOccupancy Endpoint(WorldPosition position, IReadOnlyList<MapOccupancy> objects)
    {
        foreach (var area in objects)
            if (area.Avoidance is NavigationAvoidance.None or NavigationAvoidance.Facility &&
                position.X >= area.Left && position.X < area.Right && position.Y >= area.Top && position.Y < area.Bottom)
                return area;
        return new(MapCoordinates.Center(MapCoordinates.Cell(position)), new(5, 5));
    }

    // Cover the half-open footprint completely, with equal costs at equal inward depths.
    internal static void RasterizeGradient(MapOccupancy area, int initial, int increment, Action<int, int, int> paint)
        => RasterizeGradient(area, area, initial, increment, paint);

    private static void RasterizeGradient(MapOccupancy area, MapOccupancy window, int initial, int increment,
        Action<int, int, int> paint)
    {
        // The window limits writes; inward depth always uses the complete object's boundaries.
        for (int y = (int)Math.Max(area.Top, window.Top); y < Math.Min(area.Bottom, window.Bottom); y++)
        for (int x = (int)Math.Max(area.Left, window.Left); x < Math.Min(area.Right, window.Right); x++)
        {
            int layer = (int)Math.Min(Math.Min(x - area.Left, area.Right - 1 - x),
                Math.Min(y - area.Top, area.Bottom - 1 - y));
            paint(x, y, Math.Min(250, initial + layer * increment));
        }
    }

    private bool Inside(WorldPosition p) => p.X >= 0 && p.Y >= 0 && p.X < map.FineWidth && p.Y < map.FineHeight;
    private WorldPosition Center(int node) => MapCoordinates.Center(new(node % map.Width, node / map.Width));

    internal static void RasterizeObstacle(MapOccupancy obstacle, MapOccupancy window, Footprint shape, int mobility,
        Action<int, int, int> paint)
    {
        if ((!obstacle.Hard && obstacle.Avoidance == NavigationAvoidance.None) || !obstacle.Overlaps(window)) return;
        int padding = obstacle.Hard ? 0 : shape.Width / 2 + 1;
        var field = new MapOccupancy(obstacle.Position,
            new(obstacle.Footprint.Width + 2 * padding, obstacle.Footprint.Height + 2 * padding));
        RasterizeGradient(field, window, obstacle.Hard ? mobility + 75 : 25, obstacle.Hard ? 5 : 10, paint);
    }

    internal NavigationStep Daily(WorldPosition start, MapOccupancy target, Footprint shape, TravelMode mode,
        IReadOnlyList<MapOccupancy> objects, int budget, Func<WorldPosition, bool> arrived, NavigationWorkBudget? work,
        NavigationLookahead? lookahead, bool movingTarget, ulong randomSeed, bool continueApproach, int mobility,
        Func<WorldPosition, bool>? hold = null, MapOccupancy? excluded = null, bool requireTargetClearance = false)
    {
        if ((!continueApproach && arrived(start)) || hold?.Invoke(start) == true) return new(start, 0, NavigationStatus.Arrived);
        if (budget == 0) return new(start, 0, arrived(start) ? NavigationStatus.Arrived : NavigationStatus.Waiting);
        bool recovering = lookahead is { RecoveryDays: > 0 };
        bool useStages = !movingTarget && !recovering;
        var stage = useStages ? lookahead?.IntermediatePoint(start, target.Position) : null;
        if (stage is null && lookahead?.Position is not null)
            lookahead = lookahead.Previous is null ? null : lookahead with { Position = null };
        WorldPosition destination = stage ?? target.Position;
        var initialArea = new MapOccupancy(start, map.ShapeAt(start, shape));
        var endpoint = stage is null ? ResolveEndpoint(target, objects) : Endpoint(destination, objects);
        if (!Coarse(start, destination, initialArea, endpoint, mode, objects, work, excluded))
            return new(start, 0, work?.Exhausted == true ? NavigationStatus.Planning : NavigationStatus.Unreachable) { Lookahead = lookahead };
        // Only a genuine intermediate point shortens the next search. Never chase a unit's old position.
        WorldPosition? nextStage = stage;
        if (useStages && stage is null && route.Count > NavigationLookahead.StageLength)
            nextStage = Center(route[NavigationLookahead.StageLength - 1]);
        var plan = LocalWindow(initialArea, endpoint, target.Position,
            destination, shape, objects, mobility, recovering);
        bool found = SolveLocal(plan, initialArea, target.Position, shape, mode, objects, mobility, lookahead,
            requireTargetClearance && stage is null ? arrived : null, work, out bool avoidance);
        if (!found)
            return new(start, 0, work?.Exhausted == true ? NavigationStatus.Planning : NavigationStatus.Waiting)
                { Lookahead = work?.Exhausted == true ? lookahead : Remember(start) };
        NavigationLookahead? Remember(WorldPosition endPosition)
        {
            if (!avoidance && !recovering) return nextStage is null ? null : new(nextStage);
            bool reversed = endPosition == lookahead?.Previous;
            int days = reversed || endPosition == start ? NavigationLookahead.RecoveryDuration :
                Math.Max(0, (lookahead?.RecoveryDays ?? 0) - 1);
            return new(nextStage, start, days);
        }
        var random = new NavigationRandom(randomSeed);
        var steps = ImmutableArray.CreateBuilder<WorldPosition>();
        int node = plan.Index(start), spent = 0;
        var position = start;
        var previousArea = initialArea;
        bool pursuingUnit = movingTarget && continueApproach && !requireTargetClearance;
        MapOccupancy? collision = null;
        while (fineDistance[node] != 0)
        {
            int best = SelectFineStep(node, plan.Window, shape, ref random);
            if (best < 0) break;
            var next = plan.Position(best);
            int? cost = map.StaticPassageCost(next, mode) ?? map.EndpointPassageCost(next, mode);
            var area = new MapOccupancy(next, map.ShapeAt(next, shape));
            // Expansion can introduce overlap. Permit only motion that reduces an existing overlap,
            // never entry into a new hard object; there is no teleport or permanent invalid-start state.
            foreach (var obj in nearbyHard)
                if (area.Overlaps(obj) &&
                    (!initialArea.Overlaps(obj) || Overlap(area, obj) >= Overlap(previousArea, obj)) &&
                    (collision is null || CollisionPrecedes(obj, collision.Value, plan.Window))) collision = obj;
            if (cost is null || collision is not null) break;
            if (pursuingUnit && area.ExceedsContactLimit(target, previousArea) && arrived(position)) break;
            if (cost > budget - spent)
                return new(position, spent, spent == 0 ? NavigationStatus.Waiting : NavigationStatus.Moving)
                { Steps = steps.ToImmutable(), Remainder = budget - spent, Lookahead = spent == 0 ? lookahead : Remember(position) };
            previousArea = area;
            spent += cost.Value; position = next; steps.Add(next); node = best;
            if ((!continueApproach && arrived(position)) || hold?.Invoke(position) == true) break;
        }
        if (PathSearchDiagnostics.Current is { } diagnostics) diagnostics.MaximumExpanded = Math.Max(diagnostics.MaximumExpanded, expanded);
        bool reached = arrived(position);
        return new(position, spent, reached ? NavigationStatus.Arrived : spent > 0 ? NavigationStatus.Moving : NavigationStatus.Waiting)
        {
            Steps = steps.ToImmutable(),
            // A change in formation size can overlap an intended siege target. Contact here is
            // expected even when the geometric arrival check still requires a clear footprint.
            Lookahead = reached || continueApproach && collision?.Position == target.Position ? null : Remember(position),
            Collision = collision
        };
    }

    private int SelectFineStep(int node, MapOccupancy window, Footprint shape, ref NavigationRandom random)
    {
        Span<int> adjacent = stackalloc int[4];
        int n = Neighbors(node, window.Footprint.Width, window.Footprint.Height, adjacent), best = -1;
        // Reverse relaxation charges the current cell. Only optimal successors participate in ties.
        long successorCost = fineDistance[node] - fineCosts[node];
        for (int i = 0; i < n; i++)
        {
            int candidate = adjacent[i];
            if (fineCosts[candidate] <= 0 || fineDistance[candidate] != successorCost) continue;
            if (best >= 0)
            {
                long difference = nearbyAllies.Count == 0 ? 0 :
                    AlliedOverlap(candidate, window, shape) - AlliedOverlap(best, window, shape);
                if (difference > 0 || difference == 0 && !random.ReplaceEqual()) continue;
            }
            best = candidate;
        }
        return best;
    }

    private static long Overlap(MapOccupancy a, MapOccupancy b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) *
        Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top));

    // Buildings enter the local candidate list in row-major spatial order, before field units.
    // Equal-area collision ties must not inherit the world's building identity order.
    private static bool CollisionPrecedes(MapOccupancy candidate, MapOccupancy current, MapOccupancy window)
    {
        long candidateArea = (long)candidate.Footprint.Width * candidate.Footprint.Height;
        long currentArea = (long)current.Footprint.Width * current.Footprint.Height;
        if (candidateArea != currentArea) return candidateArea > currentArea;
        bool candidateBuilding = candidate.Object?.IsSettlement == true;
        bool currentBuilding = current.Object?.IsSettlement == true;
        if (candidateBuilding != currentBuilding) return candidateBuilding;
        if (!candidateBuilding) return false;
        long row = Math.Max(window.Top, candidate.Top), currentRow = Math.Max(window.Top, current.Top);
        return row < currentRow || row == currentRow && Math.Max(window.Left, candidate.Left) < Math.Max(window.Left, current.Left);
    }

    internal MovementRoute Search(WorldPosition start, WorldPosition end, TravelMode mode,
        IReadOnlyList<MapOccupancy> objects, NavigationWorkBudget? work = null,
        bool includeSteps = true, bool includeCells = false, MapOccupancy? endpoint = null, MapOccupancy? excluded = null,
        MapOccupancy? arrivalRegion = null)
    {
        if (!Coarse(start, end, Endpoint(start, objects), endpoint is { } area ? ResolveEndpoint(area, objects) : Endpoint(end, objects), mode, objects, work, excluded)) return new(false, [], 0);
        if (arrivalRegion is { } region) return RegionRoute(start, end, region, mode, includeSteps, includeCells);
        var cells = includeCells ? ImmutableArray.CreateBuilder<MapCell>(route.Count) : null;
        var steps = includeSteps ? ImmutableArray.CreateBuilder<WorldPosition>(route.Count) : null;
        RouteTerrainCost components = new(0, 0);
        for (int i = 0; i < route.Count; i++)
        {
            var p = Center(route[i]);
            cells?.Add(MapCoordinates.Cell(p));
            steps?.Add(p);
            if (i > 0 && map.TerrainPassageCost(p, mode) is not null)
                components += map.PassageComponents(p, mode) * 5;
        }
        if (route.Count == 1) AccumulateSegment(start, end, mode, ref components);
        else
        {
            AccumulateSegment(start, Center(route[0]), mode, ref components);
            AccumulateSegment(Center(route[^1]), end, mode, ref components);
        }
        return new(true, steps?.MoveToImmutable() ?? [], map.Reweight(components))
            { Cells = cells?.MoveToImmutable() ?? [], TerrainCost = components };
    }

    // Reuse the single coarse search. Only the source offset and final boundary segment need fine coordinates.
    private MovementRoute RegionRoute(WorldPosition start, WorldPosition end, MapOccupancy region, TravelMode mode,
        bool includeSteps, bool includeCells)
    {
        var cells = includeCells ? ImmutableArray.CreateBuilder<MapCell>() : null;
        var steps = includeSteps ? ImmutableArray.CreateBuilder<WorldPosition>() : null;
        RouteTerrainCost components = new(0, 0);
        var cursor = start;
        for (int i = 0; i < route.Count; i++)
        {
            var p = Center(route[i]);
            cells?.Add(MapCoordinates.Cell(p));
            steps?.Add(p);
            if (i == 0) continue;
            if (i == 1 || region.Contains(p)) cursor = AccumulateSegment(cursor, p, mode, ref components, region);
            else
            {
                if (map.TerrainPassageCost(p, mode) is not null) components += map.PassageComponents(p, mode) * 5;
                cursor = p;
            }
            if (region.Contains(cursor)) break;
        }
        if (!region.Contains(cursor)) AccumulateSegment(cursor, end, mode, ref components, region);
        return new(true, steps?.ToImmutable() ?? [], map.Reweight(components))
            { Cells = cells?.ToImmutable() ?? [], TerrainCost = components };
    }

    private WorldPosition AccumulateSegment(WorldPosition cursor, WorldPosition to, TravelMode mode,
        ref RouteTerrainCost components, MapOccupancy? arrivalRegion = null)
    {
        while (cursor != to && !(arrivalRegion?.Contains(cursor) ?? false))
        {
            cursor = cursor.X != to.X ? cursor with { X = cursor.X + Math.Sign(to.X - cursor.X) }
                : cursor with { Y = cursor.Y + Math.Sign(to.Y - cursor.Y) };
            if (map.TerrainPassageCost(cursor, mode) is not null) components += map.PassageComponents(cursor, mode);
        }
        return cursor;
    }

    internal RouteReachability Reachable(WorldPosition start, TravelMode mode,
        IReadOnlyList<MapOccupancy> objects, Func<WorldPosition, bool> arrived,
        NavigationWorkBudget work, MapOccupancy endpoint)
    {
        var end = endpoint.Position;
        if (arrived(start)) return RouteReachability.Reachable;
        bool found = Coarse(start, end, Endpoint(start, objects), ResolveEndpoint(endpoint, objects), mode, objects, work);
        return work.Exhausted ? RouteReachability.Incomplete : found ? RouteReachability.Reachable : RouteReachability.Unreachable;
    }
}
