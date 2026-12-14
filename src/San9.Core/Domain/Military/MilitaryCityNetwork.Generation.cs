using System.Collections.Immutable;

namespace San9.Core.Domain;

public sealed partial class MilitaryCityNetwork
{
    private const int CellSize = MapCoordinates.UnitsPerCell;
    private const int MaxTies = 3;
    private const int SupplementalDirections = 2;
    private const int PreferredDirections = 4;

    // Sites use one-based geometric indices. Along a usable path, the only other city allowed
    // to cover a cell is the prospective destination. Three distinct defenders always block it.
    private struct Defenses
    {
        private int first, second;

        internal void Add(int site)
        {
            if (first == site || second == site || first < 0) return;
            if (first == 0) first = site;
            else if (second == 0) second = site;
            else first = -1;
        }

        internal readonly int Cross(int origin, int required)
        {
            if (first < 0 || second != 0 && first != origin && second != origin) return -1;
            int other = first == origin ? second : first;
            return other == 0 ? required : required == 0 || required == other ? other : -1;
        }
    }

    private readonly record struct Arrival(int Site, int Required)
    {
        internal bool Allows(int site) => Required == 0 || Required == site;
    }

    // One weighted multi-source field. Two cities are candidates where their shortest paths
    // meet. Preserve equal-cost alternatives at a junction without storing a full field per city.
    private static MilitaryCityNetwork GenerateSites(MilitaryRulebook rules, int[][] sites,
        MilitaryCityReferenceProfile reference, CancellationToken token)
    {
        int width = rules.Map.Width, height = rules.Map.Height, size = checked(width * height);
        int Index(int id)
        {
            var cell = MapCoordinates.Cell(rules.Places[id].Position);
            return cell.Y * width + cell.X;
        }
        var costs = PassageCosts(rules, reference, sites.Select(group => Index(group[0])), token);
        var defenses = Cover(rules, sites, reference, token);
        var distances = new long[size];
        Array.Fill(distances, long.MaxValue);
        var lastOffer = new Arrival[size];
        var winners = new Arrival[checked(size * MaxTies)];
        var counts = new byte[size];
        var roads = Enumerable.Range(0, sites.Length + 1).Select(_ => new Dictionary<int, long>()).ToArray();
        var queue = new PriorityQueue<int, (long Cost, int Required, int Site)>();
        int ties = 0;
        long expanded = 0;
        for (int i = 0; i < sites.Length; i++)
            Offer(Index(sites[i][0]), 0, i + 1, 0);

        while (queue.TryDequeue(out int node, out var path))
        {
            token.ThrowIfCancellationRequested();
            if (path.Cost != distances[node] || counts[node] >= MaxTies) continue;
            var arrival = new Arrival(path.Site, path.Required);
            if (!Meet(node, arrival, path.Cost)) continue;
            if (counts[node] == 1) ties++;
            winners[node * MaxTies + counts[node]++] = arrival;
            expanded++;
            int x = node % width;
            if (node >= width) Visit(node - width);
            if (x + 1 < width) Visit(node + 1);
            if (node + width < size) Visit(node + width);
            if (x > 0) Visit(node - 1);

            void Visit(int other)
            {
                if (costs[other] == 0) return;
                long next = checked(path.Cost + costs[node] + costs[other]);
                if (counts[other] != 0) Meet(other, arrival, next);
                else Offer(other, next, path.Site, path.Required);
            }
        }
        var seeds = sites.Select(group => Index(group[0])).Prepend(-1).ToArray();
        var corridors = new Corridors(width, costs, defenses, seeds, distances, token);
        corridors.Complete(roads);
        return new(SelectDirections(roads, sites), new(1, ties, corridors.Searches, expanded + corridors.Expanded));

        void Offer(int node, long cost, int site, int required)
        {
            if (costs[node] == 0 || cost > distances[node]) return;
            int next = defenses[node].Cross(site, required);
            if (next < 0 || cost == distances[node] && lastOffer[node] == new Arrival(site, next)) return;
            lastOffer[node] = new(site, next);
            distances[node] = cost;
            queue.Enqueue(node, (cost, next, site));
        }

        bool Meet(int node, Arrival arrival, long cost)
        {
            bool distinct = true;
            for (int i = 0; i < counts[node]; i++)
            {
                var winner = winners[node * MaxTies + i];
                if (winner.Site == arrival.Site) { distinct = false; continue; }
                if (!winner.Allows(arrival.Site) || !arrival.Allows(winner.Site)) continue;
                long length = checked(cost + distances[node]);
                if (length < roads[arrival.Site].GetValueOrDefault(winner.Site, long.MaxValue))
                    roads[winner.Site][arrival.Site] = roads[arrival.Site][winner.Site] = length;
            }
            return distinct;
        }
    }

    private static long[] PassageCosts(MilitaryRulebook rules, MilitaryCityReferenceProfile profile,
        IEnumerable<int> seeds, CancellationToken token)
    {
        int width = rules.Map.Width, height = rules.Map.Height;
        var costs = new long[checked(width * height)];
        for (int y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < width; x++)
            {
                var center = MapCoordinates.Center(new(x, y));
                bool water = profile.WaterShape is not null && rules.Map.IsWater(center);
                var mode = water ? TravelMode.Water : TravelMode.Land;
                if (rules.Map.CoarsePassageCost(center, mode) is > 0 &&
                    rules.Map.TerrainPassageCost(center, mode) is int cost)
                    costs[y * width + x] = (long)cost * (water ? profile.WaterCostScale : profile.LandCostScale);
            }
        }
        foreach (int seed in seeds)
            if (costs[seed] == 0) costs[seed] = Math.Max(1, rules.Map.MinimumStepCost(TravelMode.Land));

        if (LargestSide(profile) <= CellSize) return costs;
        var adjusted = (long[])costs.Clone();
        for (int i = 0; i < costs.Length; i++)
        {
            if (costs[i] == 0) continue;
            var point = MapCoordinates.Center(new(i % width, i / width));
            var shape = rules.Map.IsWater(point) && profile.WaterShape is { } naval ? naval : profile.LandShape;
            var area = new MapOccupancy(point, shape);
            if (area.Left < 0 || area.Top < 0 || area.Right > rules.Map.FineWidth || area.Bottom > rules.Map.FineHeight)
            { adjusted[i] = 0; continue; }
            for (int y = (int)area.Top / CellSize; y <= (area.Bottom - 1) / CellSize && adjusted[i] != 0; y++)
            for (int x = (int)area.Left / CellSize; x <= (area.Right - 1) / CellSize; x++)
                if (costs[y * width + x] == 0) { adjusted[i] = 0; break; }
        }
        return adjusted;
    }

    private static int LargestSide(MilitaryCityReferenceProfile profile) =>
        Math.Max(Math.Max(profile.LandShape.Width, profile.LandShape.Height),
            Math.Max(profile.WaterShape?.Width ?? 0, profile.WaterShape?.Height ?? 0));

    private static Defenses[] Cover(MilitaryRulebook rules, int[][] sites, MilitaryCityReferenceProfile reference,
        CancellationToken token)
    {
        int width = rules.Map.Width, height = rules.Map.Height;
        var defenses = new Defenses[checked(width * height)];
        for (int i = 0; i < sites.Length; i++)
        foreach (int id in sites[i])
        {
            token.ThrowIfCancellationRequested();
            var place = rules.Places[id];
            var area = rules.BuildingArea(place);
            int reach = rules.MaximumFacilityAttackRange(rules.FacilityAttack(place));
            long padding = (long)reach + LargestSide(reference);
            int top = (int)Math.Max(0, (area.Top - padding) / CellSize);
            int bottom = (int)Math.Min(height, (area.Bottom + padding + CellSize - 1) / CellSize);
            int left = (int)Math.Max(0, (area.Left - padding) / CellSize);
            int right = (int)Math.Min(width, (area.Right + padding + CellSize - 1) / CellSize);
            for (int y = top; y < bottom; y++)
            for (int x = left; x < right; x++)
            {
                var point = MapCoordinates.Center(new(x, y));
                var shape = rules.Map.IsWater(point) && reference.WaterShape is { } naval ? naval : reference.LandShape;
                if (area.DistanceTo(new(point, shape)) <= reach) defenses[y * width + x].Add(i + 1);
            }
        }
        return defenses;
    }
}
