using San9.Content.Scenarios;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Navigation;

/// <summary>Terrain-only estimates for discovering opportunities, never for authorizing an order.</summary>
internal sealed class MarchRanges(ScenarioInitialState content, MilitaryRulebook rules)
{
    private readonly Lazy<Terrain> terrain = new(() => Terrain.Create(content, rules));
    private Layout? current;

    internal sealed record Terrain(int Width, int Budget, long[] Costs)
    {
        internal static Terrain Create(ScenarioInitialState content, MilitaryRulebook rules)
        {
            if (!content.AiPolicy.Military.Formations.TryGetValue(AiFormationRole.March, out int land) ||
                !rules.ValidFormationPair(land, rules.BasicNavalFormationId) || rules.Formations[land].MovementBudget <= 0)
                return new(0, 0, []);
            var travel = rules.Travel(land, rules.BasicNavalFormationId);
            int width = travel.Map.Width;
            var costs = new long[checked(width * travel.Map.Height)];
            for (int i = 0; i < costs.Length; i++)
            {
                var center = MapCoordinates.Center(new(i % width, i / width));
                costs[i] = (long)(travel.Map.PassageCost(center, travel.Shape, travel.Mode, []) ?? 0) *
                    MapCoordinates.UnitsPerCell;
            }
            return new(width, travel.DailyBudget, costs);
        }
    }

    internal readonly record struct Site(int Id, int Cell, bool City);

    internal Layout For(IReadOnlyList<SettlementState> settlements)
    {
        var sites = new List<Site>(settlements.Count);
        foreach (var s in settlements)
        {
            if (s.IsDormant || s.IsDestroyed || !rules.TryPlace(s, out var place)) continue;
            var cell = MapCoordinates.Cell(place.Position);
            sites.Add(new(s.Id, cell.Y * rules.Map.Width + cell.X, s.Kind == SettlementKind.City));
        }
        // A projection can move or rebuild a facility under the same id. Keep a single
        // recent layout across turns, and let earlier projections retain their own rows.
        lock (terrain)
        {
            if (current is null || !current.Sites.SequenceEqual(sites))
                current = new(content, terrain.Value, sites);
            return current;
        }
    }

    internal sealed class Layout(ScenarioInitialState content, Terrain map, IReadOnlyList<Site> sites)
    {
        private readonly long[] reached = new long[map.Costs.Length];
        private readonly HashSet<int> cities = [];
        private readonly PriorityQueue<int, long> queue = new();
        private readonly Dictionary<int, IReadOnlyDictionary<int, int>> rows = [];
        internal IReadOnlyList<Site> Sites { get; } = sites;

        internal IReadOnlyDictionary<int, int> From(int id)
        {
            lock (rows)
            {
                if (rows.TryGetValue(id, out var row)) return row;
                return rows[id] = Search(id);
            }
        }

        // One bounded flood per queried origin. Retain only the arrival times at posts.
        private Dictionary<int, int> Search(int id)
        {
            int width = map.Width;
            long budget = map.Budget;
            var costs = map.Costs;
            int home = content.RegionCityIds.GetValueOrDefault(id, id);
            int first = -1;
            cities.Clear();
            foreach (var site in Sites)
            {
                if (site.Id == id) first = site.Cell;
                if (site.City && site.Id != home) cities.Add(site.Cell);
            }
            if (first < 0 || budget == 0) return [];
            Array.Fill(reached, -1L);
            queue.Clear();
            reached[first] = 0;
            queue.Enqueue(first, 0);
            long horizon = cities.Count == 0 ? ResponseDays * budget : long.MaxValue;
            while (queue.TryDequeue(out int node, out long cost) && cost <= horizon)
            {
                if (horizon == long.MaxValue && cities.Contains(node))
                    horizon = Math.Max(ResponseDays * budget, cost + ReinforcementWindow * budget);
                if (node >= width) Visit(node - width);
                if (node % width > 0) Visit(node - 1);
                if (node < costs.Length - width) Visit(node + width);
                if (node % width + 1 < width) Visit(node + 1);

                void Visit(int next)
                {
                    // Entry cost is independent of predecessor, so the first offer is optimal.
                    long step = costs[next];
                    if (reached[next] >= 0 || step == 0 || step > horizon - cost) return;
                    reached[next] = cost + step;
                    queue.Enqueue(next, cost + step);
                }
            }
            var days = new Dictionary<int, int>();
            foreach (var site in Sites)
            {
                long cost = reached[site.Cell];
                if (cost >= 0 && cost <= horizon)
                    days[site.Id] = (int)Math.Min(int.MaxValue, (cost + budget - 1) / budget);
            }
            return days;
        }
    }
}
