using System.Collections.Immutable;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Authoring;

/// <summary>Rebuild the opening from the original assignments on every preview and on confirmation.</summary>
internal static class ScenarioShuffle
{
    public static ScenarioInitialState Apply(ScenarioInitialState source, OpeningShuffle options)
    {
        var participants = source.Forces.Where(f => !f.IsDormant && !f.IsBarbarian &&
            !options.FixedForceIds.Contains(f.Id)).Select(f => f.Id).ToHashSet();
        var cities = source.Settlements.Where(s => !s.IsDormant && s.Kind == SettlementKind.City &&
                s.CanHostPersons && s.OwnerId is int id && participants.Contains(id))
            .GroupBy(s => s.OwnerId!.Value).ToDictionary(g => g.Key, g => g.Select(s => s.Id).Order().ToArray());
        if (cities.Count < 2) return source;
        if (options.Officers != OfficerShuffle.Off) source = AssignOfficers(source, cities, options);
        if (options.Territories) source = ExchangeTerritories(source, cities, options.Seed);
        source.Validate();
        return source;
    }

    private static void Shuffle<T>(T[] items, StableRandom random, bool moveEveryItem = false)
    {
        // Excluding the current index produces a single cycle, so even two countries always trade.
        for (int i = items.Length - 1; i > 0; --i)
        {
            int other = (int)(random.NextUInt64() % (ulong)(moveEveryItem ? i : i + 1));
            (items[i], items[other]) = (items[other], items[i]);
        }
    }

    private readonly record struct Post(int Owner, int Place, int? Office);

    private static ScenarioInitialState AssignOfficers(ScenarioInitialState source, Dictionary<int, int[]> cities,
        OpeningShuffle options)
    {
        var leaders = source.Information.Corps.Select(c => c.LeaderId)
            .Concat(source.Forces.SelectMany(f => new[] { f.LeaderId, f.AdviserId })).OfType<int>().ToHashSet();
        var serving = source.Officers.Select(o => o.State).Where(o => !o.IsDormant && o.IsServing &&
            o.OwnerId is int id && cities.ContainsKey(id)).OrderBy(o => o.Id).ToArray();
        var pool = serving.Where(o => o.Status == OfficerStatus.Serving && o.SettlementId.HasValue &&
            !o.IsCommander && !leaders.Contains(o.Id)).ToArray();
        if (pool.Length == 0) return source;
        var posts = pool.Select(o => new Post(o.OwnerId!.Value, o.SettlementId!.Value, o.OfficeId)).ToArray();
        if (options.Officers == OfficerShuffle.EqualSize)
            posts = Equalize(posts, serving, cities, new(StableRandom.DeriveSeed(options.Seed, "opening-sizes")));
        Shuffle(pool, new(StableRandom.DeriveSeed(options.Seed, "opening-officers")));
        var loyalty = new StableRandom(StableRandom.DeriveSeed(options.Seed, "opening-loyalty"));
        var assigned = new Dictionary<int, OfficerState>();
        for (int i = 0; i < pool.Length; i++)
        {
            var post = posts[i];
            var person = pool[i] with { SettlementId = post.Place, OfficeId = post.Office };
            if (person.OwnerId != post.Owner)
            {
                person = person with { OwnerId = post.Owner, StatusStartYear = source.Year,
                    ForceLoyalties = ImmutableDictionary<int, int>.Empty };
                person = person.WithLoyaltyDefault(source.DefaultLoyalty).WithLoyalty(post.Owner, 80 + (int)(loyalty.NextUInt64() % 21));
            }
            assigned.Add(person.Id, person);
        }
        return source with { Officers = source.Officers.Select(o => assigned.TryGetValue(o.State.Id, out var state)
            ? o with { State = state } : o).ToArray() };
    }

    private static Post[] Equalize(Post[] posts, OfficerState[] serving, Dictionary<int, int[]> cities, StableRandom random)
    {
        var owners = cities.Keys.Order().ToArray();
        Shuffle(owners, random);
        Shuffle(posts, random);
        var existing = posts.ToLookup(p => p.Owner);
        var totals = serving.CountBy(o => o.OwnerId!.Value).ToDictionary();
        var occupied = serving.Where(o => o.SettlementId.HasValue).CountBy(o => o.SettlementId!.Value).ToDictionary();
        var sizes = owners.ToDictionary(id => id, id => totals.GetValueOrDefault(id) - existing[id].Count());
        var quotas = owners.ToDictionary(id => id, _ => 0);
        for (int i = 0; i < posts.Length; ++i)
        {
            int owner = owners.MinBy(id => sizes[id]);
            sizes[owner]++;
            quotas[owner]++;
        }
        var result = new List<Post>(posts.Length);
        foreach (int id in owners)
        {
            result.AddRange(existing[id].OrderByDescending(p => p.Office.HasValue).Take(quotas[id]));
            for (int i = existing[id].Count(); i < quotas[id]; i++)
            {
                int place = cities[id].MinBy(city => occupied.GetValueOrDefault(city));
                occupied[place] = occupied.GetValueOrDefault(place) + 1;
                result.Add(new(id, place, null));
            }
        }
        return result.ToArray();
    }

    private static ScenarioInitialState ExchangeTerritories(ScenarioInitialState source, Dictionary<int, int[]> cities, ulong seed)
    {
        var sites = source.Settlements.ToDictionary(s => s.Id);
        var excluded = source.Units.Select(u => u.OwnerId).Concat(source.AttackRequests
            .Select(r => sites[r.TargetSettlementId].OwnerId).OfType<int>()).ToHashSet();
        var capitals = source.Officers.Where(o => o.State.Status == OfficerStatus.Ruler && o.State.OwnerId.HasValue)
            .ToDictionary(o => o.State.OwnerId!.Value, o => o.State.SettlementId);
        var roots = source.Information.Corps.Where(c => c.IsRoot).ToDictionary(c => c.OwnerId, c => c.Id);
        var facilities = sites.Values.Where(s => s.Kind == SettlementKind.Facility && !s.IsDormant && s.OwnerId.HasValue)
            .OrderBy(s => s.Id).ToLookup(s => s.OwnerId!.Value);
        var moves = new Dictionary<int, int>();
        var transferred = new Dictionary<int, SettlementInitialState>();
        var recalled = new HashSet<int>();
        int[] OrderedCities(int owner) => cities[owner].OrderByDescending(id => id == capitals.GetValueOrDefault(owner)).ToArray();
        foreach (var group in cities.Keys.Where(id => !excluded.Contains(id)).Order().GroupBy(id => cities[id].Length))
        {
            var owners = group.ToArray();
            if (owners.Length < 2) continue;
            var destinations = owners.ToArray();
            Shuffle(destinations, new(StableRandom.DeriveSeed(seed, "opening-territories") ^ (ulong)group.Key), moveEveryItem: true);
            foreach (var (owner, destination) in owners.Zip(destinations))
            {
                var origin = OrderedCities(owner);
                var target = OrderedCities(destination);
                foreach (var (from, to) in origin.Zip(target))
                {
                    moves.Add(from, to);
                    transferred.Add(to, sites[to] with { OwnerId = owner, CorpsId = sites[from].CorpsId ?? roots[owner] });
                }
                // A fort can belong to a different force than the city surrounding it.
                foreach (var site in facilities[destination])
                {
                    int? corps = source.RegionCityIds.TryGetValue(site.Id, out int city) && target.Contains(city)
                        ? transferred[city].CorpsId : roots[owner];
                    transferred.Add(site.Id, site with { OwnerId = owner, CorpsId = corps });
                }
                var available = new Queue<int>(facilities[destination].Where(s => s.CanHostPersons).Select(s => s.Id));
                foreach (var site in facilities[owner].Where(s => s.CanHostPersons))
                {
                    if (available.TryDequeue(out int to)) moves.Add(site.Id, to);
                    else
                    {
                        int home = source.RegionCityIds.GetValueOrDefault(site.Id, origin[0]);
                        moves.Add(site.Id, origin.Contains(home) ? moves[home] : target[0]);
                        recalled.Add(site.Id);
                    }
                }
            }
        }
        return source with
        {
            Settlements = source.Settlements.Select(s => transferred.GetValueOrDefault(s.Id, s)).ToArray(),
            Officers = source.Officers.Select(o => o.State.IsServing && o.State.SettlementId is int from &&
                moves.TryGetValue(from, out int to) ? o with { State = o.State with
                { SettlementId = to, IsCommander = o.State.IsCommander && !recalled.Contains(from) } } : o).ToArray()
        };
    }
}
