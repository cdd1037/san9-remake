using System.Collections.Immutable;

namespace San9.Core.Domain;

public sealed partial class MilitaryCityNetwork
{
    // A third city may win the race to a narrow pass without actually controlling the pass.
    // Look for direct alternatives among the two-hop neighbors of the initial field only.
    private sealed class Corridors(int width, long[] costs, Defenses[] defenses, int[] seeds,
        long[] distances, CancellationToken token)
    {
        private readonly int[] visited = new int[costs.Length];
        private readonly PriorityQueue<int, (long Estimate, long NegativeCost, int Node)> queue = new();
        private readonly long minimum = costs.Where(c => c > 0).DefaultIfEmpty(0).Min();
        internal int Searches { get; private set; }
        internal long Expanded { get; private set; }

        internal void Complete(Dictionary<int, long>[] roads)
        {
            var proposals = new Dictionary<(int First, int Second), long>();
            for (int a = 1; a < roads.Length; a++)
            {
                token.ThrowIfCancellationRequested();
                var via = new Dictionary<int, long>();
                foreach (var (middle, first) in roads[a])
                foreach (var (b, second) in roads[middle])
                {
                    if (b == a || roads[a].ContainsKey(b)) continue;
                    long limit = checked(first + second);
                    if (limit < via.GetValueOrDefault(b, long.MaxValue)) via[b] = limit;
                }
                foreach (int b in via.Keys.Where(b => via[b] > LowerBound(seeds[a], seeds[b]))
                    .OrderBy(b => Squared(seeds[a], seeds[b])).ThenBy(b => b).Take(SupplementalDirections))
                    proposals[a < b ? (a, b) : (b, a)] = via[b];
            }

            foreach (var ((a, b), limit) in proposals)
            {
                if (DirectCost(a, b, limit) is long cost)
                    roads[a][b] = roads[b][a] = cost;
            }
        }

        private long Squared(int a, int b)
        {
            long dx = a % width - b % width, dy = a / width - b / width;
            return dx * dx + dy * dy;
        }

        private long LowerBound(int a, int b) =>
            2 * minimum * (Math.Abs(a % width - b % width) + Math.Abs(a / width - b / width));

        // Reuse the distance buffer from the field. The route through the intermediary gives a
        // strict ceiling for A*, so a distant pair never needs a second map-wide distance field.
        private long? DirectCost(int a, int b, long limit)
        {
            int start = seeds[a], end = seeds[b];
            Searches++;
            queue.Clear();
            Offer(start, 0);
            while (queue.TryDequeue(out int node, out var priority))
            {
                token.ThrowIfCancellationRequested();
                long cost = -priority.NegativeCost;
                if (cost != distances[node]) continue;
                Expanded++;
                if (node == end) return cost;
                int x = node % width;
                if (node >= width) Visit(node - width);
                if (x + 1 < width) Visit(node + 1);
                if (node + width < costs.Length) Visit(node + width);
                if (x > 0) Visit(node - 1);

                void Visit(int next)
                {
                    if (costs[next] != 0) Offer(next, checked(cost + costs[node] + costs[next]));
                }
            }
            return null;

            void Offer(int node, long cost)
            {
                if (visited[node] == Searches && distances[node] <= cost || defenses[node].Cross(a, b) < 0) return;
                long estimate = checked(cost + LowerBound(node, end));
                if (estimate >= limit) return;
                visited[node] = Searches;
                distances[node] = cost;
                queue.Enqueue(node, (estimate, -cost, node));
            }
        }
    }

    // Keep a sparse graph without stranding an island. Discard a secondary link only when
    // both cities already have enough shorter choices and two shorter links can replace it.
    private static ImmutableArray<CityConnection> SelectDirections(Dictionary<int, long>[] roads, int[][] sites)
    {
        var cutoffs = roads.Select(r => r.Values.Order().Skip(PreferredDirections - 1).FirstOrDefault(long.MaxValue)).ToArray();
        var links = ImmutableArray.CreateBuilder<CityConnection>();
        for (int a = 1; a < roads.Length; a++)
        foreach (var (b, cost) in roads[a])
        {
            if (a >= b) continue;
            if (cutoffs[a] < cost && cutoffs[b] < cost &&
                roads[a].Any(p => p.Value < cost && roads[b].GetValueOrDefault(p.Key, long.MaxValue) < cost)) continue;
            int from = sites[a - 1][0], to = sites[b - 1][0];
            links.Add(new(from, to));
            links.Add(new(to, from));
        }
        return links.ToImmutable();
    }
}
