namespace San9.Core.Domain;

internal sealed partial class BattlefieldPathSearch
{
    private readonly record struct LocalPlan(MapOccupancy Window, WorldPosition Target, MapOccupancy Endpoint, bool Final)
    {
        public int Index(WorldPosition p) => (p.Y - (int)Window.Top) * Window.Footprint.Width + p.X - (int)Window.Left;
        public WorldPosition Position(int index) => new((int)Window.Left + index % Window.Footprint.Width,
            (int)Window.Top + index / Window.Footprint.Width);
    }

    private LocalPlan LocalWindow(
        MapOccupancy initialArea, MapOccupancy endpoint, WorldPosition target, WorldPosition destination,
        Footprint shape, IReadOnlyList<MapOccupancy> objects, int mobility, bool recovering)
    {
        var currentShape = initialArea.Footprint;
        int prefix = Math.Min(route.Count, Math.Max(3, (mobility + currentShape.Width + 4) / 5));
        // A coarse center may be free while the whole formation cannot stand there.
        // Look past the obstruction before choosing the local goal, within a fixed extra four cells.
        int limit = Math.Min(route.Count, prefix + 4);
        if (recovering) prefix = limit;
        bool detour = recovering;
        while (prefix < limit)
        {
            var candidate = Center(route[prefix - 1]);
            var body = new MapOccupancy(candidate, map.ShapeAt(candidate, shape));
            bool blocked = false;
            foreach (var obj in objects)
                if (obj.Hard && obj.Position != target && body.Overlaps(obj)) { blocked = true; break; }
            if (!blocked) break;
            detour = true;
            prefix++;
        }
        WorldPosition fineTarget = prefix == route.Count ? destination : Center(route[prefix - 1]);
        var fineEndpoint = prefix == route.Count ? endpoint : Endpoint(fineTarget, objects);
        int left = (int)initialArea.Left, top = (int)initialArea.Top, right = (int)initialArea.Right, bottom = (int)initialArea.Bottom;
        for (int i = 0; i < prefix; i++)
        {
            int x = route[i] % map.Width * 5, y = route[i] / map.Width * 5;
            left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x + 5); bottom = Math.Max(bottom, y + 5);
        }
        left = (int)Math.Min(left, fineEndpoint.Left); top = (int)Math.Min(top, fineEndpoint.Top);
        right = (int)Math.Max(right, fineEndpoint.Right); bottom = (int)Math.Max(bottom, fineEndpoint.Bottom);
        int margin = (currentShape.Width + 1) / 2 + 2;
        if (!detour)
        {
            var envelope = new MapOccupancy(new((left + right) / 2, (top + bottom) / 2),
                new(right - left, bottom - top));
            foreach (var obj in objects)
                if (obj.Hard && obj.Position != target && envelope.IntersectsExpanded(obj, margin))
                { detour = true; break; }
        }
        if (detour) margin += 8;
        left = Math.Max(0, left - margin); top = Math.Max(0, top - margin);
        right = Math.Min(map.FineWidth, right + margin); bottom = Math.Min(map.FineHeight, bottom + margin);
        int width = right - left, height = bottom - top;
        return new(new(new(left + width / 2, top + height / 2), new(width, height)), fineTarget, fineEndpoint, prefix == route.Count);
    }

    private bool SolveLocal(LocalPlan plan, MapOccupancy initialArea, WorldPosition target, Footprint shape,
        TravelMode mode, IReadOnlyList<MapOccupancy> objects, int mobility, NavigationLookahead? lookahead,
        Func<WorldPosition, bool>? arrival, NavigationWorkBudget? work, out bool avoidance)
    {
        var (window, fineTarget, fineEndpoint, final) = plan;
        int left = (int)window.Left, top = (int)window.Top, right = (int)window.Right, bottom = (int)window.Bottom;
        int width = window.Footprint.Width, height = window.Footprint.Height;
        Allocate(checked(width * height), true);
        for (int y = top; y < bottom; y++) for (int x = left; x < right; x++)
            fineCosts[(y - top) * width + x - left] = map.StaticPassageCost(new(x, y), mode) is null ? 0 : FineBaseCost;
        avoidance = PaintObstacles(objects, window, initialArea, shape, target, mobility, lookahead is { RecoveryDays: > 0 });
        int source = plan.Index(initialArea.Position);
        int end = plan.Index(fineTarget);
        RelaxFine(initialArea, source);
        RelaxFine(fineEndpoint, end);
        void RelaxFine(MapOccupancy area, int selected)
        {
            if (fineCosts[selected] == 0) fineCosts[selected] = 1;
            for (int y = (int)Math.Max(top, area.Top); y < Math.Min(bottom, area.Bottom); y++)
            for (int x = (int)Math.Max(left, area.Left); x < Math.Min(right, area.Right); x++)
            {
                int index = (y - top) * width + x - left;
                if (fineCosts[index] == 0) fineCosts[index] = 251;
            }
        }
        if (avoidance && lookahead?.Previous is { } last && window.Contains(last) && last != fineTarget)
        {
            int previous = plan.Index(last);
            if (fineCosts[previous] > 0) fineCosts[previous] = Math.Max(20, fineCosts[previous]);
        }
        bool masked = MaskClearance(window, initialArea, target, shape);
        // A work site can be traversable without being a valid stopping position. At the final
        // approach, route to legal arrival positions instead of the site's occupied center.
        Func<int, bool>? arrivalGoal = arrival is not null && final ? LegalArrivals(plan, shape, mode, arrival) : null;
        bool SearchLocal() => Solve(fineCosts, fineDistance, width, height, source, end, work, true, FineBaseCost, arrivalGoal);
        if (SearchLocal()) return true;
        if (!masked || work?.Exhausted == true) return false;
        // A sealed passage must still resolve contact in the original order.
        for (int i = 0; i < width * height; i++) fineCosts[i] = Math.Abs(fineCosts[i]);
        return SearchLocal();
    }

    private Func<int, bool> LegalArrivals(LocalPlan plan, Footprint shape, TravelMode mode, Func<WorldPosition, bool> arrived) =>
        index =>
        {
            var candidate = plan.Position(index);
            return arrived(candidate) && map.PassageCost(candidate, shape, mode, nearbyHard) is not null;
        };

    private bool PaintObstacles(IReadOnlyList<MapOccupancy> objects, MapOccupancy window, MapOccupancy initialArea,
        Footprint shape, WorldPosition target, int mobility, bool recovering)
    {
        var currentShape = initialArea.Footprint;
        int left = (int)window.Left, top = (int)window.Top, width = window.Footprint.Width;
        nearbyHard.Clear();
        nearbyAllies.Clear();
        bool avoidance = false;
        int softLimit = 0;
        foreach (var obj in objects)
        {
            if (obj.Hard)
            {
                if (!obj.IntersectsExpanded(window, Math.Max(shape.Width, shape.Height))) continue;
                nearbyHard.Add(obj);
                if (obj.Position != target) avoidance = true;
                RasterizeObstacle(obj, window, currentShape, mobility, Paint);
            }
            else if (!recovering && obj.Avoidance != NavigationAvoidance.None && obj.Overlaps(window))
            {
                if (obj.Avoidance == NavigationAvoidance.Friendly)
                {
                    nearbyAllies.Add(obj);
                    if (initialArea.Overlaps(obj)) continue;
                }
                avoidance = true;
                // Prefer free lanes, but never pay the old 25..250 per step to pass a soft body.
                softLimit = obj.SharesDestination ? 6 : obj.Avoidance == NavigationAvoidance.Friendly ? 7 : 9;
                RasterizeObstacle(obj, window, currentShape, mobility, PaintSoft);
            }
        }
        void PaintSoft(int x, int y, int value) => Paint(x, y, Math.Min(softLimit, 6 + (value - 25) / 20));
        void Paint(int x, int y, int value)
        {
            int index = (y - top) * width + x - left;
            if (fineCosts[index] != 0) fineCosts[index] = Math.Max(fineCosts[index], value);
        }
        return avoidance;
    }

    // At equal cost, fan out without buying a detour to leave a shared departure tile.
    private long AlliedOverlap(int index, MapOccupancy window, Footprint shape)
    {
        var p = new WorldPosition((int)window.Left + index % window.Footprint.Width,
            (int)window.Top + index / window.Footprint.Width);
        var area = new MapOccupancy(p, map.ShapeAt(p, shape));
        long total = 0;
        foreach (var other in nearbyAllies) total += area.OverlapArea(other);
        return total;
    }

    private bool MaskClearance(MapOccupancy window, MapOccupancy initialArea, WorldPosition target, Footprint shape)
    {
        int left = (int)window.Left, top = (int)window.Top, right = (int)window.Right, bottom = (int)window.Bottom;
        int width = window.Footprint.Width;
        // Prefer a collision-free detour. If none exists, preserve the contact attempt so a
        // gate still blocks passage and can become the combat target. Check the actual shore shape.
        // A smaller object completely inside the destination cannot close an approach lane.
        // Leave collision precedence to the authoritative step in this case.
        MapOccupancy? destination = null;
        foreach (var obj in nearbyHard)
            if (obj.Position == target) { destination = obj; break; }
        bool hasClearanceMask = false;
        foreach (var obj in nearbyHard)
        {
            if (obj.Position == target || initialArea.Overlaps(obj) ||
                destination is { } area && area.Left <= obj.Left && area.Right >= obj.Right &&
                area.Top <= obj.Top && area.Bottom >= obj.Bottom) continue;
            for (int y = (int)Math.Max(top, obj.Top - shape.Height); y < Math.Min(bottom, obj.Bottom + shape.Height); y++)
            for (int x = (int)Math.Max(left, obj.Left - shape.Width); x < Math.Min(right, obj.Right + shape.Width); x++)
            {
                var p = new WorldPosition(x, y);
                int index = (y - top) * width + x - left;
                if (fineCosts[index] > 0 && new MapOccupancy(p, map.ShapeAt(p, shape)).Overlaps(obj))
                {
                    // A negative cost excludes this center, retaining its contact cost for a sealed lane.
                    fineCosts[index] = -fineCosts[index];
                    hasClearanceMask = true;
                }
            }
        }
        return hasClearanceMask;
    }
}
