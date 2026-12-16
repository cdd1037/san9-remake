using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.AI;

internal sealed partial class OriginalAiMilitary
{
    internal const int MaximumWaveSize = 5;
    internal const int AttackMorale = 90;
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
        (int Land, int? Naval) Formations, long Potential)
    {
        internal AttackOrigin? Spare { get; init; }
    }

    private AttackOrigin? Origin(SettlementState place, bool request, Post? guard = null)
    {
        uint minimum = MinimumAttack(place);
        if (place.Morale < (request ? 70 : AttackMorale) || place.Soldiers < (request ? 10000 : minimum) ||
            People(place.Id).Length < 2) return null;
        long reserve = Math.Max(Reserve(place), guard?.Guard ?? 0);
        if (place.Soldiers - reserve < minimum) return null;
        var commanders = AvailableCommanders(place.Id, guard);
        if (commanders.Length < 2 || Capacity(commanders[0]) < minimum) return null;
        var formation = guard?.CommanderId is null ? AttackFormation(place.Id) : Basic([commanders[0]]);
        if (formation is not { } pair) return null;
        var strength = CommandStrength(place, commanders, pair, request ? 1 : limit - attempts, request ? Corps.Treasury.Money : OffensiveFunds);
        long potential = Math.Min(strength.First, place.Soldiers - reserve);
        return potential < minimum ? null : new(place, commanders, reserve, pair, potential);
    }

    private AttackOrigin[] Origins() => WorkSources.Select(s => Origin(s, false)).OfType<AttackOrigin>().ToArray();

    private bool CanStage(SettlementState source, SettlementState target, bool directed)
    {
        if (City(source.Id) == City(target.Id) || Geography.Borders(source.Id, target.Id)) return true;
        // A distant facility in a neighboring district is not a staging point for the whole district.
        if (target.Kind == SettlementKind.Facility && !directed) return false;
        return source.Kind == SettlementKind.City && (Near(source.Id, target.Id) || Near(target.Id, source.Id));
    }

    private SettlementState[] BarbarianObjectives(int city, AttackOrigin[] local, OriginalAiCorpsState strategy)
    {
        var geography = Geography;
        var nearby = Related(city).Concat(local.SelectMany(o => geography.Neighbors(o.Place.Id))
            .Select(p => engine.GetSettlement(p.Id)).OfType<SettlementState>())
            .DistinctBy(s => s.Id).Where(s => Target(s) && s.Facility?.BuilderUnitId is null &&
                local.Any(o => CanStage(o.Place, s, s.Id == strategy.TargetSettlementId))).ToArray();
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

    private void Attack(OriginalAiState state, OriginalAiCorpsState strategy)
    {
        var group = state.Forces.FirstOrDefault(f => f.ForceId == Owner)?.Group ?? OriginalAiGroup.Unassigned;
        if (!Force.IsBarbarian)
        {
            PlanCampaigns(strategy, group);
            return;
        }
        if (!More || Corps.Treasury.Money < 500) return;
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
            foreach (var objective in BarbarianObjectives(city, local, strategy))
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
                    issued = Review(target, origins, origin, regions, group, target.Id == strategy.TargetSettlementId)
                        is { } plan && ExecuteAssault(plan, group);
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

    private sealed record Assault(SettlementState Target, AttackOrigin Lead, ImmutableArray<int> Regions,
        List<AttackSource> Sources, AttackSupport Support, long Defense, AssaultPolicy Policy, bool Directed)
    {
        internal long Required => Policy.MinimumWave(Defense) - Support.Total;
    }

    // Planning must not spend an attempt, reserve a person, or advance a random stream.
    private Assault? Review(SettlementState target, AttackOrigin[] origins, AttackOrigin lead,
        ImmutableArray<int> regions, OriginalAiGroup group, bool directed, SettlementState? intervening = null)
    {
        // The campaign survey has already checked the actual objective's staging area.
        var candidates = Force.IsBarbarian ? origins.Where(o => CanStage(o.Place, target, directed)).ToArray() : origins;
        bool build = regions.Length > 2 && rules.ConstructionFormations is not null && lead.Place.Kind == SettlementKind.City;
        if (candidates.Length == 0 && !build) return null;
        // Screen against troops already present. Reinforcements on both sides
        // depend on the earliest viable approach, which is not known yet.
        long defense = Defense(target, 0);
        var policy = PolicyFor(target, group);
        var support = Committed(target, int.MaxValue);
        long demand = support.Own == 0 ? 0 : Demand(target) * (target.Soldiers == 0 ? 200 : policy.DemandPercent) / 100;
        // Only a column arriving in the next xun can cover every possible departure.
        // More distant commitments are re-evaluated against the selected approach.
        if (support.Own > 0 && support.Own >= Math.Max(defense, demand))
        {
            var near = Committed(target, ReinforcementWindow);
            if (near.Own > 0 && near.Own >= Math.Max(Defense(target, 2 * ReinforcementWindow), demand)) return null;
        }

        // Construction on this side of an intervening fort does not require a legal assault through it.
        if (build && !candidates.Contains(lead) && Strength(target, [lead], group, defense, support.Total, policy, preview: true))
            return new(target, lead, regions, [], support, defense, policy, directed);
        if (candidates.Length == 0 || !build && candidates.Sum(c => c.Potential) < policy.MinimumWave(defense) - support.Total ||
            !Strength(target, candidates, group, defense, support.Total, policy, preview: true)) return null;
        var sources = new List<AttackSource>();
        foreach (var candidate in candidates)
            if (Approach(candidate, target, candidate == lead ? intervening : null) is { } source) sources.Add(source);
        if (sources.Count == 0) return null;
        int deadline = sources.Min(s => s.Days) + ReinforcementWindow;
        defense = Defense(target, deadline);
        if (support.Total > 0) support = Committed(target, deadline);
        if (support.Own > 0 && support.Own >= Math.Max(defense, demand)) return null;
        if (!build && sources.Sum(s => s.Origin.Potential) + support.Total < policy.MinimumWave(defense)) return null;
        return new(target, lead, regions, sources, support, defense, policy, directed);
    }

    private bool ExecuteAssault(Assault assault, OriginalAiGroup group, Reserves? reserves = null)
    {
        var (target, lead, regions, sources, support, defense, policy, directed) = assault;
        var ready = sources.Select(s => s.Origin).ToArray();
        if (!Strength(target, ready.Length == 0 ? [lead] : ready, group, defense, support.Total, policy, preview: false))
            return false;
        if ((ready.Length == 0 || ready.Contains(lead)) && rules.ConstructionFormations is not null &&
            AlternateConstructionRegion(lead.Place, regions) is int site && Construct(lead, group, site)) return true;
        if (!More || sources.Count == 0) return false;
        long baseDemand = Demand(target);
        long demand = baseDemand * (target.Soldiers == 0 ? 200 : policy.DemandPercent) / 100;
        long relief = 0;
        if (support.Total == 0 && target.Soldiers > 0)
            (demand, relief) = OpeningDemand(target, sources, policy, baseDemand, defense);
        return LaunchWave(assault, demand - support.Own, relief, reserves);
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
            if (place is null || Origin(place, true, GuardAt(place, current.Id)) is not { } source ||
                Approach(source, current, null) is not { } approach) continue;
            used++;
            var members = AttackPeople(source.Officers, true);
            var plan = PlanSortie(place, members, (uint)source.Potential,
                new(MilitaryOrderKind.AttackSettlement, null, current.Id), current, null, false, false, 0,
                Corps.Treasury.Money, waypoint: approach.Waypoint);
            // The promise fixes the destination. Never redirect this order to a different city.
            if (!Force.IsBarbarian && plan is not null && AssessMarch(place, current.Id, plan.Route,
                plan.Command.FormationId, plan.Command.NavalFormationId, plan.Command.Soldiers,
                members.Max(m => Ability(m).Leadership)) is { } risk)
            {
                var exposure = new WaveExposure();
                exposure.Add(risk, 0, plan.Command.Soldiers);
                if (exposure.EffectiveCredit(plan.Command.Soldiers, PolicyFor(current)) < MinimumAttack(place)) continue;
            }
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
        if (AttackFormation(source.Id) is not { } pair || !rules.TryPlace(source, out _)) return null;
        var path = Connection(source, target, rules.Travel(pair.Land, pair.Naval));
        if (path.Status != RouteReachability.Reachable) return null;
        var encountered = ImmutableArray.CreateBuilder<int>();
        var visited = new HashSet<int>();
        var geography = Geography;
        foreach (var cell in path.Cells)
        {
            if (rules.RegionAt(MapCoordinates.Center(cell)) is int region && visited.Add(region)) encountered.Add(region);
            if (geography.BuildingAt(cell) is not int id || id == source.Id ||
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
