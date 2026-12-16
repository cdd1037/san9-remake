using San9.Application.AI.Planning;
using San9.Core.Domain;

namespace San9.Application.AI.Military.Navigation;

// A strategic risk estimate for optional long hauls. Region hops alone cannot tell
// which side of a frontier the actual route will use.
internal sealed class ConvoyCorridors(CorpsForces forces, StrategicGeography geography)
{
    internal StrategicGeography Geography { get; } = geography;
    private readonly Dictionary<int, HashSet<int>> exposed = [];

    private bool Hostile(int id) => forces.GetSettlement(id) is
        { IsDestroyed: false, IsDormant: false, OwnerId: int owner } && owner != forces.Owner && forces.StrategicOpponent(owner);

    internal bool Exposed(SettlementState source, SettlementState destination)
    {
        var map = forces.Rules;
        var start = map.Place(source).Position;
        var end = map.Place(destination).Position;
        if (map.RegionAt(start) is not int from || map.RegionAt(end) is not int to || from == to) return false;
        if (exposed.TryGetValue(to, out var risky) && !risky.Contains(from)) return false;
        if (!CrossesEnemy(MapCoordinates.Cell(start), MapCoordinates.Cell(end))) return false;
        if (risky is null) exposed[to] = risky = ExposedOrigins(to);
        return risky.Contains(from);
    }

    private bool CrossesEnemy(MapCell a, MapCell b)
    {
        var map = forces.Rules;
        int steps = Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y));
        int Sample(int fromCell, int toCell, int i) =>
            (int)(((long)fromCell * (steps - i) + (long)toCell * i + steps / 2) / steps);
        for (int i = 1; i < steps; i++)
        {
            int x = Sample(a.X, b.X, i), y = Sample(a.Y, b.Y, i);
            if (map.RegionIds[y * map.Map.Width + x] is int id && Hostile(id)) return true;
        }
        return false;
    }

    // Reverse breadth-first search. Each layer is complete before the next is
    // expanded, so an equally short open alternative always wins, even at a merge.
    private HashSet<int> ExposedOrigins(int destination)
    {
        var depth = new Dictionary<int, int> { [destination] = 0 };
        var risky = new HashSet<int>();
        var queue = new Queue<int>();
        queue.Enqueue(destination);
        while (queue.TryDequeue(out int current))
        {
            int next = depth[current] + 1;
            bool blocked = risky.Contains(current) || Hostile(current);
            foreach (int origin in Geography.IncomingRegions(current))
            {
                if (depth.TryAdd(origin, next))
                {
                    if (blocked) risky.Add(origin);
                    queue.Enqueue(origin);
                }
                else if (!blocked && depth[origin] == next) risky.Remove(origin);
            }
        }
        return risky;
    }
}
