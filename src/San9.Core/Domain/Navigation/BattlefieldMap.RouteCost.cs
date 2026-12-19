using System.Collections.Immutable;

namespace San9.Core.Domain;

public sealed partial class BattlefieldMap
{
    // Geometry is shared. Only the last approach depends on the actual body and siege range.
    internal RouteCostEstimate Measure(ImmutableArray<MapCell> cells, WorldPosition start, MapOccupancy target,
        TravelMode mode, Func<WorldPosition, bool>? arrived = null, long margin = 0)
    {
        if (cells.IsEmpty) return new(RouteReachability.Unreachable);
        var cursor = start;
        RouteTerrainCost components = default;
        for (int i = 1; i < cells.Length; i++)
        {
            // Preserve the offset on the unchanged axis, including at a waypoint.
            var center = i == cells.Length - 1 ? target.Position : MapCoordinates.Center(cells[i]);
            var next = cells[i].Y == cells[i - 1].Y ? cursor with { X = center.X } : cursor with { Y = center.Y };
            int length = Math.Abs(next.X - cursor.X) + Math.Abs(next.Y - cursor.Y);
            if (length != MapCoordinates.UnitsPerCell || arrived is not null && NearBoundary(next))
            {
                if (WalkTo(next)) return Result(MapCoordinates.Cell(cursor) == cells[i] ? i + 1 : i);
            }
            else
            {
                if (TerrainPassageCost(next, mode) is not null)
                    components += PassageComponents(next, mode) * MapCoordinates.UnitsPerCell;
                cursor = next;
            }
        }
        WalkTo(target.Position);
        return Result(cells.Length);

        bool NearBoundary(WorldPosition p)
        {
            long padding = margin + MapCoordinates.UnitsPerCell;
            return p.X >= target.Left - padding && p.X < target.Right + padding &&
                p.Y >= target.Top - padding && p.Y < target.Bottom + padding;
        }

        // A coarse edge can cross the entire contact band between sample points.
        bool WalkTo(WorldPosition to)
        {
            while (cursor != to)
            {
                cursor = cursor.X != to.X ? cursor with { X = cursor.X + Math.Sign(to.X - cursor.X) }
                    : cursor with { Y = cursor.Y + Math.Sign(to.Y - cursor.Y) };
                if (TerrainPassageCost(cursor, mode) is null) continue;
                components += PassageComponents(cursor, mode);
                if (arrived?.Invoke(cursor) == true) return true;
            }
            return false;
        }

        RouteCostEstimate Result(int count) => new(RouteReachability.Reachable, Reweight(components))
            { Cells = count == cells.Length ? cells : cells[..count], TerrainCost = components };
    }
}
