using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Authoring;

internal static partial class ScenarioShuffle
{
    private static ScenarioInitialState RedistributeTerritories(ScenarioInitialState source,
        Dictionary<int, int[]> cities, NewGameSetup setup)
    {
        var sites = source.Settlements.ToDictionary(s => s.Id);
        foreach (var unit in source.Units) cities.Remove(unit.OwnerId);
        foreach (var request in source.AttackRequests)
            if (sites[request.TargetSettlementId].OwnerId is int owner) cities.Remove(owner);

        var vacant = sites.Values.Where(s => s.Kind == SettlementKind.City && s.CanHostPersons &&
            !s.IsDormant && s.OwnerId is null && s.Soldiers == 0 && s.Wounded == 0).Select(s => s.Id).ToHashSet();
        if (cities.Count == 0 || cities.Count == 1 && vacant.Count == 0) return source;

        var pool = cities.Values.SelectMany(ids => ids).Concat(vacant).Order().ToArray();
        var neighbors = source.CityConnections.OrderBy(c => c.ToCityId).ToLookup(c => c.FromCityId, c => c.ToCityId);
        var reserved = setup.Forces.Select(f => f.CityId).ToHashSet();
        var occupied = setup.Placements.Where(p => p.JoinForce && !reserved.Contains(p.CityId))
            .Select(p => p.CityId).Intersect(pool).ToHashSet();
        var random = new StableRandom(StableRandom.DeriveSeed(setup.Shuffle.Seed, "opening-territories"));
        var owners = cities.Keys.Order().ToArray();
        var best = source;
        (int Moved, bool Shifted) bestScore = (0, false);

        // Try the seed's normal layout first so founding a force or deploying an officer on
        // the preview does not reroll it. Constrain later attempts if those choices conflict.
        const int attemptsPerPass = 32;
        for (int attempt = 0; attempt < 2 * attemptsPerPass; attempt++)
        {
            Shuffle(owners, random);
            Shuffle(pool, random);
            var free = pool.ToHashSet();
            bool constrain = attempt >= attemptsPerPass;
            if (constrain) free.ExceptWith(reserved);
            var layout = new Dictionary<int, int[]>();
            foreach (int owner in owners.OrderByDescending(id => cities[id].Length))
            {
                int size = cities[owner].Length;
                IEnumerable<int> starts = constrain && size == 1 ? pool.OrderByDescending(occupied.Contains) : pool;
                var region = TakeRegion(starts, size, free, neighbors, random);
                if (region is null) break;
                layout.Add(owner, region);
            }
            if (layout.Count != cities.Count || free.Overlaps(occupied) ||
                layout.Values.Any(region => reserved.Overlaps(region))) continue;

            int moved = layout.Count(p => p.Value.Any(city => sites[city].OwnerId != p.Key));
            if (moved == 0) continue;
            bool shifted = layout.Values.Any(region => vacant.Overlaps(region));
            if ((moved, shifted).CompareTo(bestScore) <= 0) continue;
            var candidate = RelocateGarrisons(source, sites, cities, layout, pool);
            if (candidate is null) continue;
            best = candidate;
            bestScore = (moved, shifted);
            if (moved == cities.Count && (shifted || vacant.Count == 0)) break;
        }
        return best;
    }

    // Grow the largest countries first. A failed flood only rules out its own component
    // for this country; the remaining smaller countries can still use it.
    private static int[]? TakeRegion(IEnumerable<int> starts, int size, HashSet<int> free,
        ILookup<int, int> neighbors, StableRandom random)
    {
        var seen = new HashSet<int>();
        foreach (int start in starts)
        {
            if (!free.Contains(start) || !seen.Add(start)) continue;
            var region = new List<int>(size) { start };
            for (int i = 0; i < region.Count && region.Count < size; i++)
            {
                var adjacent = neighbors[region[i]].Where(free.Contains).ToArray();
                Shuffle(adjacent, random);
                foreach (int city in adjacent)
                {
                    if (seen.Add(city)) region.Add(city);
                    if (region.Count == size) break;
                }
            }
            if (region.Count != size) continue;
            free.ExceptWith(region);
            return region.ToArray();
        }
        return null;
    }

    private static ScenarioInitialState? RelocateGarrisons(ScenarioInitialState source,
        Dictionary<int, SettlementInitialState> sites, Dictionary<int, int[]> cities,
        Dictionary<int, int[]> layout, int[] pool)
    {
        var capitals = source.Officers.Where(o => o.State.Status == OfficerStatus.Ruler && o.State.OwnerId.HasValue)
            .ToDictionary(o => o.State.OwnerId!.Value, o => o.State.SettlementId);
        var moves = new Dictionary<int, int>();
        var recalled = new HashSet<int>();
        var changed = pool.ToDictionary(id => id, id => sites[id] with
            { OwnerId = null, CorpsId = null, Soldiers = 0, Wounded = 0, Morale = 0 });
        foreach (var (owner, region) in layout)
        {
            var origin = cities[owner].OrderByDescending(id => id == capitals.GetValueOrDefault(owner));
            foreach (var (from, to) in origin.Zip(region))
            {
                moves.Add(from, to);
                changed[to] = changed[to] with { OwnerId = owner, CorpsId = sites[from].CorpsId };
            }
        }

        // A fort can belong to a different force than its surrounding city. Protect the
        // actual owner's garrison, and only reassign facilities inside the shuffled area.
        var facilities = sites.Values.Where(s => s.Kind == SettlementKind.Facility && !s.IsDormant &&
            (s.OwnerId is int id ? layout.ContainsKey(id) : s.Soldiers == 0 && s.Wounded == 0) &&
            source.RegionCityIds.TryGetValue(s.Id, out int city) && changed.ContainsKey(city)).OrderBy(s => s.Id).ToArray();
        foreach (var site in facilities)
        {
            var city = changed[source.RegionCityIds[site.Id]];
            changed.Add(site.Id, site with { OwnerId = city.OwnerId, CorpsId = city.CorpsId,
                Soldiers = 0, Wounded = 0, Morale = 0 });
        }
        var destinations = facilities.Where(s => s.CanHostPersons).ToLookup(s => changed[s.Id].OwnerId);
        foreach (var group in facilities.Where(s => s.OwnerId.HasValue).GroupBy(s => s.OwnerId!.Value))
        {
            int owner = group.Key;
            var available = new Queue<int>(destinations[owner].Select(s => s.Id));
            foreach (var site in group)
            {
                if (!site.CanHostPersons || !available.TryDequeue(out int to))
                {
                    int home = source.RegionCityIds[site.Id];
                    to = sites[home].OwnerId == owner ? moves[home] : layout[owner][0];
                    recalled.Add(site.Id);
                }
                moves.Add(site.Id, to);
            }
        }
        // Round morale only once, even when several outposts return to the same city.
        foreach (var group in moves.GroupBy(move => move.Value, move => sites[move.Key]))
        {
            var target = changed[group.Key];
            long soldiers = group.Sum(s => (long)s.Soldiers);
            long wounded = group.Sum(s => (long)s.Wounded);
            if (soldiers > target.SoldierCapacity || wounded > MilitaryRulebook.WoundedCapacity) return null;
            int morale = soldiers == 0 ? 0 : (int)(group.Sum(s => (long)s.Morale * s.Soldiers) / soldiers);
            changed[group.Key] = target with { Soldiers = (uint)soldiers, Wounded = (uint)wounded, Morale = morale };
        }
        return source with
        {
            Settlements = source.Settlements.Select(s => changed.GetValueOrDefault(s.Id, s)).ToArray(),
            Officers = source.Officers.Select(o => o.State.IsServing && o.State.SettlementId is int from &&
                moves.TryGetValue(from, out int to) ? o with { State = o.State with
                { SettlementId = to, IsCommander = o.State.IsCommander && !recalled.Contains(from) } } : o).ToArray()
        };
    }
}
