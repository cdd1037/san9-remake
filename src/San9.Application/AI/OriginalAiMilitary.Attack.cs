using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    private const int MaximumWaveSize = 5;
    private const int ReinforcementWindow = 10;

    // A reference for opportunity cost, not a range limit. Only whole extra xun reduce the
    // contribution. Explicit objectives and neighboring footholds tolerate longer approaches.
    private static int PreferredDays(SettlementState target) => target.Kind == SettlementKind.City ? 60 : 24;

    private long MarchCredit(SettlementState source, SettlementState target, long soldiers, int days, bool directed)
    {
        long normal = PreferredDays(target);
        long extra = Math.Max(0, days - normal) / ReinforcementWindow * ReinforcementWindow;
        if (extra == 0) return soldiers;
        if (directed || Geography.Borders(source.Id, target.Id)) normal *= 2;
        return soldiers * normal / (normal + extra);
    }

    private IEnumerable<SettlementState> Related(int place)
    {
        var geography = Geography;
        foreach (int city in CityNeighbors.NearbyCities(City(place)))
            foreach (int id in geography.District(city))
                if (engine.GetSettlement(id) is { } s) yield return s;
    }

    private long Demand(SettlementState target)
    {
        if (target.OwnerId is not null)
            return (long)target.Soldiers * (1000 - Math.Max(0, 200 - target.Durability)) / 1000;
        long soldiers = 0, count = 0;
        foreach (var place in Related(target.Id))
            if (place.OwnerId != Owner) { soldiers += place.Soldiers; count++; }
        return soldiers / Math.Max(1, count) * 40 / 100;
    }

    private sealed record AttackOrigin(SettlementState Place, OfficerState[] Officers, long Reserve,
        (int Land, int? Naval) Formations, long Potential);

    private AttackOrigin? Origin(SettlementState place, bool request)
    {
        uint minimum = MinimumAttack(place);
        if (place.Morale < (request ? 70 : 90) || place.Soldiers < (request ? 10000 : minimum) ||
            People(place.Id).Length < 2) return null;
        long reserve = Reserve(place);
        if (place.Soldiers - reserve < minimum) return null;
        var commanders = CommandersAt(place.Id);
        if (Capacity(commanders[0]) < minimum || AttackFormation(place.Id) is not { } pair) return null;
        long potential = 0;
        int count = Math.Min(Math.Min(request ? 1 : MaximumWaveSize, limit - attempts), commanders.Length - 1);
        for (int i = 0; i < count; i++) potential += Capacity(commanders[i]);
        return new(place, commanders, reserve, pair, Math.Min(potential, place.Soldiers - reserve));
    }

    private AttackOrigin[] Origins() => WorkSources.Select(s => Origin(s, false)).OfType<AttackOrigin>().ToArray();

    private bool CanStage(SettlementState source, SettlementState target, bool directed)
    {
        if (City(source.Id) == City(target.Id) || Geography.Borders(source.Id, target.Id)) return true;
        // A distant facility in a neighboring district is not a staging point for the whole district.
        if (target.Kind == SettlementKind.Facility && !directed) return false;
        return source.Kind == SettlementKind.City && (Near(source.Id, target.Id) || Near(target.Id, source.Id));
    }

    private SettlementState[] Objectives(int city, AttackOrigin[] local, OriginalAiCorpsState strategy)
    {
        var geography = Geography;
        var nearby = Related(city).Concat(local.SelectMany(o => geography.Neighbors(o.Place.Id))
            .Select(p => engine.GetSettlement(p.Id)).OfType<SettlementState>())
            .DistinctBy(s => s.Id).Where(s => Target(s) && s.Facility?.BuilderUnitId is null &&
                local.Any(o => CanStage(o.Place, s, s.Id == strategy.TargetSettlementId))).ToArray();
        if (Force.IsBarbarian)
        {
            int Chance(int owner)
            {
                int relation = World.Relations.FirstOrDefault(r => r.FirstId == Math.Min(Owner, owner) &&
                    r.SecondId == Math.Max(Owner, owner))?.Value ?? 50;
                int hostility = Math.Max(0, 89 - relation);
                return hostility * hostility / 100;
            }
            return nearby.Where(s => s.OwnerId is int owner && (s.Kind == SettlementKind.City
                ? random.Percent(Chance(owner)) : s.Soldiers >= 50000 && random.Percent(40)))
                .OrderByDescending(s => s.Soldiers).ToArray();
        }

        int Priority(SettlementState s) => s.Id == strategy.TargetSettlementId ? 0 :
            s.Kind == SettlementKind.City ? s.OwnerId is null ? 3 : s.OwnerId == strategy.TargetForceId ? 1 : 2 :
            s.OwnerId is null ? 5 : 4;
        long Cost(SettlementState s)
        {
            int distance = local.Min(o => TravelEstimate(o.Place, s, o.Formations));
            long defense = s.Soldiers;
            if (s.Kind == SettlementKind.City)
                foreach (int id in geography.District(s.Id))
                    if (id != s.Id && engine.GetSettlement(id) is { } guard && guard.OwnerId == s.OwnerId)
                        defense += guard.Soldiers / 2;
            return defense + 500L * distance + 500L * Math.Max(0, distance - PreferredDays(s));
        }
        return nearby.OrderBy(Priority).ThenBy(Cost).ToArray();
    }

    private void Attack(OriginalAiState state, OriginalAiCorpsState strategy)
    {
        if (!More || Corps.Treasury.Money < 500) return;
        var group = state.Forces.FirstOrDefault(f => f.ForceId == Owner)?.Group ?? OriginalAiGroup.Unassigned;
        var origins = Origins();
        var cities = origins.GroupBy(o => City(o.Place.Id)).OrderByDescending(g => g.Sum(o => o.Potential))
            .Select(g => g.Key).ToArray();
        foreach (int city in cities)
        {
            if (!More || Corps.Treasury.Money < 500) break;
            var local = origins.Where(o => City(o.Place.Id) == city).ToArray();
            if (local.Length == 0) continue;
            var before = World;
            var evaluated = new HashSet<int>();
            bool issued = false;
            foreach (var objective in Objectives(city, local, strategy))
            {
                if (!More) break;
                if (evaluated.Contains(objective.Id)) continue;
                bool directed = objective.Id == strategy.TargetSettlementId;
                if (!MayAdvance(objective, origins, directed)) continue;
                // A blocked first approach need not suppress a nearby harbor's independent route.
                foreach (var origin in local.Where(o => CanStage(o.Place, objective, directed))
                    .OrderByDescending(o => o.Potential).ThenBy(o => TravelEstimate(o.Place, objective, o.Formations)).Take(2))
                {
                    var target = AttackTargetAlongRoute(origin.Place, objective, out var regions);
                    if (target is null || !evaluated.Add(target.Id)) continue;
                    issued = PlanAttack(target, origins, origin, regions, group, target.Id == strategy.TargetSettlementId, evaluated);
                    if (issued || !More || target.Id == objective.Id) break;
                }
                if (issued) break;
            }
            if (!ReferenceEquals(before, World) && More) origins = Origins();
        }
    }

    private bool MayAdvance(SettlementState target, AttackOrigin[] origins, bool directed)
    {
        long needed = PolicyFor(target).MinimumWave(target.Soldiers);
        foreach (var origin in origins)
        {
            if (!CanStage(origin.Place, target, directed)) continue;
            needed -= origin.Potential;
            if (needed <= 0) return true;
            if (origin.Place.Kind == SettlementKind.City && target.Soldiers > origin.Place.Soldiers / 2 &&
                rules.ConstructionFormations is not null && content.UnbuiltPlaces.Length > 0) return true;
        }
        return World.Units.Any(u => Active(u) && u.EffectiveOrder is { Kind: MilitaryOrderKind.AttackSettlement } order &&
            order.SettlementId == target.Id && PartnersAgainst(target, u.OwnerId));
    }

    private bool PlanAttack(SettlementState target, AttackOrigin[] origins, AttackOrigin origin,
        ImmutableArray<int> regions, OriginalAiGroup group, bool directed, HashSet<int> evaluated)
    {
        var candidates = origins.Where(o => CanStage(o.Place, target, directed)).ToArray();
        bool canBuild = regions.Length > 2 && rules.ConstructionFormations is not null && origin.Place.Kind == SettlementKind.City;
        if (candidates.Length == 0 && !canBuild) return false;
        long defense = Defense(target);
        var policy = PolicyFor(target, group);
        long baseDemand = Demand(target);
        long demand = baseDemand * (target.Soldiers == 0 ? 200 : policy.DemandPercent) / 100;
        var support = Committed(target, int.MaxValue);
        if (support.Own > 0 && support.Own >= Math.Max(defense, demand)) return false;
        long required = policy.MinimumWave(defense) - support.Total;
        // Optimistic checks may rule a wave out. They cannot authorize one.
        // A site on this side of an intervening fort remains usable even when that fort is too far
        // from the front for an independent assault. It grants no permission to send battle units.
        if (canBuild && !candidates.Contains(origin) && Strength(target, [origin], group, defense, support.Total, policy, preview: false) &&
            AlternateConstructionRegion(origin.Place, regions) is int site && Construct(origin.Place, group, site)) return true;
        if (candidates.Length == 0 || !canBuild && candidates.Sum(c => c.Potential) < required) return false;
        if (!Strength(target, candidates, group, defense, support.Total, policy, preview: true)) return false;

        var sources = new List<AttackSource>();
        foreach (var candidate in candidates)
        {
            if (AttackRoute(candidate, target) is not { } route) continue;
            var commander = candidate.Officers[0];
            uint troops = (uint)Math.Min(candidate.Potential, Capacity(commander));
            var risk = AssessMarch(candidate.Place, target.Id, route, candidate.Formations.Land,
                candidate.Formations.Naval, troops, Ability(commander).Leadership);
            sources.Add(new(candidate, route.Days, risk));
        }
        if (sources.Count == 0) return false;
        if (support.Total > 0)
        {
            int deadline = sources.Min(s => s.Days) + ReinforcementWindow;
            support = Committed(target, deadline);
            required = policy.MinimumWave(defense) - support.Total;
        }
        var ready = sources.Select(s => s.Origin).ToArray();
        if (!Strength(target, ready, group, defense, support.Total, policy, preview: false)) return false;
        if (target.Kind == SettlementKind.Facility && !Force.IsBarbarian && support.Total == 0 &&
            TryCoveringCity(target, origins, sources, group, evaluated)) return true;
        if (!More) return false;
        if (canBuild && ready.Contains(origin) && AlternateConstructionRegion(origin.Place, regions) is int region &&
            Construct(origin.Place, group, region)) return true;
        if (!More) return false;
        long relief = 0;
        if (support.Total == 0 && target.Soldiers > 0)
            (demand, relief) = OpeningDemand(target, sources, policy, baseDemand, defense);
        return LaunchWave(target, sources, demand - support.Own, required, support, directed, relief, policy);
    }

    // Only a facility can trigger this comparison. The alternative city is planned once
    // with its own eligibility, construction conflicts and route, with no chained diversions.
    private bool TryCoveringCity(SettlementState target, AttackOrigin[] origins, List<AttackSource> sources,
        OriginalAiGroup group, HashSet<int> evaluated)
    {
        var main = sources.MaxBy(s => s.Value(Math.Min(s.Origin.Potential, Capacity(s.Origin.Officers[0]))))!;
        if (main.Risk?.Strongest is not { Guard: > 0 } exposure ||
            exposure.Battery.Site is not { Kind: SettlementKind.City } city || city.OwnerId != target.OwnerId ||
            city.Soldiers > target.Soldiers || evaluated.Contains(city.Id) || !Target(city) ||
            !CanStage(main.Origin.Place, city, false) || !MayAdvance(city, origins, false)) return false;
        if (AttackTargetAlongRoute(main.Origin.Place, city, out var prefix)?.Id != city.Id) return false;
        evaluated.Add(city.Id);
        return PlanAttack(city, origins, main.Origin, prefix, group, false, evaluated);
    }

    private Route? AttackRoute(AttackOrigin origin, SettlementState target)
    {
        var pair = origin.Formations;
        var route = RouteFrom(origin.Place, pair.Land, pair.Naval,
            new(MilitaryOrderKind.AttackSettlement, null, target.Id), Policies());
        return route is { HostileBuilding: false } ? route : null;
    }

    private void FulfillRequest()
    {
        var request = World.Simulation.AttackRequests.FirstOrDefault(r => r.RequestedForceId == Owner && r.RemainingXun > 0);
        if (request is null || !World.Forces.Any(f => f.Id == request.RequesterForceId && !f.IsEliminated) ||
            engine.GetSettlement(request.TargetSettlementId) is not { } target || !Target(target) || target.OwnerId != request.TargetForceId)
            return;
        if (target.Kind != SettlementKind.City && World.Units.Any(u =>
            FieldUnit(u) && u.OwnerId == Owner && u.EffectiveOrder?.SettlementId == target.Id)) return;
        // The obligation is a separate, sequential decision. Never roll a second team after the first met demand.
        int used = 0;
        long assigned = 0;
        foreach (int home in WorkSources.Where(s => Local(s.Id, target.Id)).OrderByDescending(s => s.Soldiers).Select(s => s.Id).ToArray())
        {
            if (!More || used == 2 || !World.Simulation.AttackRequests.Contains(request) ||
                engine.GetSettlement(request.TargetSettlementId) is not { } current || !Target(current) ||
                current.OwnerId != request.TargetForceId || assigned > 2 * Demand(current)) break;
            var place = WorkSources.FirstOrDefault(s => s.Id == home);
            if (place is null || Origin(place, true) is not { } source || AttackRoute(source, current) is null) continue;
            used++;
            var members = AttackPeople(source.Officers, true);
            var plan = PlanSortie(place, members, (uint)source.Potential,
                new(MilitaryOrderKind.AttackSettlement, null, current.Id), current, null, false, false, 0, Corps.Treasury.Money);
            if (Send(plan?.Command))
                assigned += plan!.Command.Soldiers;
        }
    }

    private SettlementState? AttackTargetAlongRoute(SettlementState source, SettlementState target, out ImmutableArray<int> regions)
    {
        regions = [];
        bool ConstructionConflict(int region) => World.Units.Any(u => Direct(u) && Active(u) && u.EffectiveOrder is
            { Kind: MilitaryOrderKind.Construct, Construction: { } construction } && construction.RegionId == region);
        if (ConstructionConflict(target.Id)) return null;
        if (AttackFormation(source.Id) is not { } pair || !rules.TryPlace(source, out var origin)) return null;
        var travel = rules.Travel(pair.Land, pair.Naval);
        paths++;
        var path = planning.TerrainRoutes.FindRouteIntoRange(travel.Map, origin.Position, rules.SettlementArea(target), travel.Shape, travel.Mode);
        if (!path.Reachable) return null;
        var encountered = ImmutableArray.CreateBuilder<int>();
        var visited = new HashSet<int>();
        var geography = Geography;
        foreach (var step in path.Steps)
        {
            if (rules.RegionAt(step) is int region && visited.Add(region)) encountered.Add(region);
            if (geography.BuildingAt(MapCoordinates.Cell(step)) is not int id || id == source.Id ||
                engine.GetSettlement(id) is not { } building || Obstacle(building)) continue;
            if (ConstructionConflict(building.Id)) return null;
            if (building.OwnerId is int owner && StrategicOpponent(owner))
            {
                regions = encountered.ToImmutable();
                return building;
            }
        }
        regions = encountered.ToImmutable();
        return target;
    }
}
