using System.Collections.Immutable;

namespace San9.Core.Domain;

internal sealed partial class BattlefieldPathSearch
{
    private const int ContactSlideLimit = 12;

    private MapOccupancy? Collision(MapOccupancy previous, MapOccupancy next, MapOccupancy window)
    {
        MapOccupancy? hit = null;
        foreach (var obstacle in nearbyHard)
        {
            // Growth can cause an existing overlap. Only allow steps that reduce it.
            if (!next.Overlaps(obstacle) || next.OverlapArea(obstacle) < previous.OverlapArea(obstacle)) continue;
            if (hit is null || CollisionPrecedes(obstacle, hit.Value, window)) hit = obstacle;
        }
        return hit;
    }

    // Buildings enter the local candidate list in row-major spatial order, before field units.
    // Equal-area collision ties must not inherit the world's building identity order.
    private static bool CollisionPrecedes(MapOccupancy candidate, MapOccupancy current, MapOccupancy window)
    {
        if (candidate.Area != current.Area) return candidate.Area > current.Area;
        bool candidateBuilding = candidate.Object?.IsSettlement == true;
        bool currentBuilding = current.Object?.IsSettlement == true;
        if (candidateBuilding != currentBuilding) return candidateBuilding;
        if (!candidateBuilding) return false;
        long row = Math.Max(window.Top, candidate.Top), currentRow = Math.Max(window.Top, current.Top);
        return row < currentRow || row == currentRow && Math.Max(window.Left, candidate.Left) < Math.Max(window.Left, current.Left);
    }

    // Once several attackers are in contact, aiming at the center every day pulls
    // them back together. Only look along the edge, never detour around the target.
    private NavigationStep? SharedContact(MapOccupancy start, MapOccupancy target,
        IReadOnlyList<MapOccupancy> objects, int budget, NavigationWorkBudget? work)
    {
        bool shared = false, crowded = false;
        foreach (var other in objects)
        {
            if (!other.SharesDestination || !other.Touches(target) || map.IsWater(other.Position)) continue;
            shared = true;
            if (start.OverlapArea(other) * 2 >= Math.Min(start.Area, other.Area))
            {
                crowded = true;
                break;
            }
        }
        if (!shared) return null;
        if (!crowded) return new(start.Position, 0, NavigationStatus.Arrived);

        // Check both directions on a face, and both faces at a corner. A straight
        // run must lead to a free position even if today's budget only covers part.
        int length = ContactSlideLimit + 1;
        (int X, int Y) direction = default;
        if (start.Right == target.Left || start.Left == target.Right)
        {
            Consider(0, -1);
            Consider(0, 1);
        }
        if (start.Bottom == target.Top || start.Top == target.Bottom)
        {
            Consider(-1, 0);
            Consider(1, 0);
        }
        if (work?.Exhausted == true) return new(start.Position, 0, NavigationStatus.Planning);
        if (direction == default) return new(start.Position, 0, NavigationStatus.Arrived);

        var steps = ImmutableArray.CreateBuilder<WorldPosition>();
        var position = start.Position;
        int spent = 0;
        for (int i = 0; i < length; i++)
        {
            var next = new WorldPosition(position.X + direction.X, position.Y + direction.Y);
            int cost = map.StaticPassageCost(next, TravelMode.Land)!.Value;
            if (cost > budget - spent) break;
            steps.Add(next);
            position = next;
            spent += cost;
        }
        return new(position, spent, NavigationStatus.Arrived)
        {
            Steps = steps.ToImmutable(), Remainder = steps.Count < length ? budget - spent : 0
        };

        void Consider(int dx, int dy)
        {
            var previous = start;
            for (int i = 1; i < length; i++)
            {
                if (work is not null && !work.TryExpand()) return;
                var p = new WorldPosition(previous.Position.X + dx, previous.Position.Y + dy);
                var body = new MapOccupancy(p, start.Footprint);
                if (!body.Touches(target) || map.StaticPassageCost(p, TravelMode.Land) is null || map.IsWater(p)) return;
                bool free = true;
                foreach (var other in objects)
                {
                    if (!body.Overlaps(other)) continue;
                    if (other.Hard) return;
                    if (other.Avoidance == NavigationAvoidance.None) continue;
                    if (body.OverlapArea(other) > previous.OverlapArea(other)) return;
                    free = false;
                }
                if (free)
                {
                    length = i;
                    direction = (dx, dy);
                    return;
                }
                previous = body;
            }
        }
    }
}
