using System.Collections.Immutable;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Authoring;

/// <summary>Rebuild the opening from the original assignments on every preview and on confirmation.</summary>
internal static partial class ScenarioShuffle
{
    public static ScenarioInitialState Apply(ScenarioInitialState source, NewGameSetup setup)
    {
        var options = setup.Shuffle;
        var participants = source.Forces.Where(f => !f.IsDormant && !f.IsBarbarian &&
            !options.FixedForceIds.Contains(f.Id)).Select(f => f.Id).ToHashSet();
        var cities = source.Settlements.Where(s => !s.IsDormant && s.Kind == SettlementKind.City &&
                s.CanHostPersons && s.OwnerId is int id && participants.Contains(id))
            .GroupBy(s => s.OwnerId!.Value).ToDictionary(g => g.Key, g => g.Select(s => s.Id).Order().ToArray());
        if (cities.Count == 0) return source;
        if (cities.Count > 1 && options.Officers != OfficerShuffle.Off) source = AssignOfficers(source, cities, options);
        if (options.Territories) source = RedistributeTerritories(source, cities, setup);
        source.Validate();
        return source;
    }

    private static void Shuffle<T>(T[] items, StableRandom random)
    {
        for (int i = items.Length - 1; i > 0; --i)
        {
            int other = (int)(random.NextUInt64() % (ulong)(i + 1));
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
}
