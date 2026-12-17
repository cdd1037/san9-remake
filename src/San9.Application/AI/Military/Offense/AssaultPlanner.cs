using System.Collections.Immutable;
using San9.Application.AI.Military.Campaigns;
using San9.Application.AI.Military.Intelligence;
using San9.Application.AI.Military.Navigation;
using San9.Core.Domain;
using static San9.Application.AI.Military.MilitaryCriteria;

namespace San9.Application.AI.Military.Offense;

internal sealed class AssaultPlanner(CorpsForces forces, MilitaryOrders orders, MilitaryNavigation navigation,
    BattlefieldAssessment battlefield, AssaultEstimate estimates, MarchApproach approaches,
    ConstructionPlanner construction, WavePlanner waves, AiRandom random)
{
    private bool Strength(SettlementState target, AttackOrigin[] sources, AiGroup group,
        long defense, long committed, AssaultPolicy policy, bool preview)
    {
        if (committed >= 10000 && !sources.Any(s => battlefield.Pressure(s.Place.Id).Length > 0)) return true;
        long usable = committed, soldiers = 0;
        // A thinly held neighboring city still ties down reserves. Its lone officer cannot lend troops.
        foreach (var place in forces.WorkSources)
            if (place.Kind == SettlementKind.City && place.Soldiers < 10000 && place.Morale >= 90 &&
                forces.People(place.Id).Length != 0 && forces.MarchDays(place, target) <= ResponseDays)
                usable -= 10000 - place.Soldiers;
        foreach (var origin in sources)
        {
            long reserve = origin.Reserve;
            if (!preview && group == AiGroup.Favored && forces.Fortified(origin.Place))
                foreach (var enemy in forces.Nearby(origin.Place))
                    if (enemy.Id != target.Id && enemy.Durability > 0 && enemy.Facility?.BuilderUnitId is null &&
                        enemy.OwnerId is int owner && forces.StrategicOpponent(owner) && !navigation.Obstacle(enemy))
                        reserve = Math.Max(reserve, enemy.Soldiers / 2);
            soldiers += origin.Place.Soldiers;
            usable += origin.Place.Soldiers - reserve;
        }
        if (usable > defense * policy.AdvantagePercent / 100) return true;
        if (group != AiGroup.ReducedActivity || soldiers < 70000 || battlefield.Coalition(target) || forces.Aggressive) return false;
        int ambition = forces.Force.LeaderId is int ruler ? forces.GetOfficer(ruler)?.Ambition ?? 0 : 0;
        return preview || random.Percent(ambition + 5);
    }

    // Planning must not spend an attempt, reserve a person, or advance a random stream.
    internal Assault? Review(SettlementState target, AttackOrigin[] origins, AttackOrigin lead,
        ImmutableArray<int> regions, AiGroup group, bool directed, SettlementState? intervening = null)
    {
        // The campaign survey has already checked the actual objective's staging area.
        var candidates = forces.Force.IsBarbarian ? origins.Where(o => forces.CanStage(o.Place, target, directed)).ToArray() : origins;
        bool build = regions.Length > 2 && forces.Rules.ConstructionFormations is not null && lead.Place.Kind == SettlementKind.City;
        if (candidates.Length == 0 && !build) return null;
        // Screen against troops already present. Reinforcements on both sides
        // depend on the earliest viable approach, which is not known yet.
        long defense = battlefield.Defense(target, 0);
        var policy = estimates.PolicyFor(target, group);
        var support = battlefield.Committed(target, int.MaxValue);
        long demand = support.Own == 0 ? 0 : estimates.Demand(target) * (target.Soldiers == 0 ? 200 : policy.DemandPercent) / 100;
        // Only a column arriving in the next xun can cover every possible departure.
        // More distant commitments are re-evaluated against the selected approach.
        if (support.Own > 0 && support.Own >= Math.Max(defense, demand))
        {
            var near = battlefield.Committed(target, ReinforcementWindow);
            if (near.Own > 0 && near.Own >= Math.Max(battlefield.Defense(target, 2 * ReinforcementWindow), demand)) return null;
        }

        // Construction on this side of an intervening fort does not require a legal assault through it.
        if (build && !candidates.Contains(lead) && Strength(target, [lead], group, defense, support.Total, policy, preview: true))
            return new(target, lead, regions, [], support, defense, policy, directed);
        if (candidates.Length == 0 || !build && candidates.Sum(c => c.Potential) < policy.MinimumWave(defense) - support.Total ||
            !Strength(target, candidates, group, defense, support.Total, policy, preview: true)) return null;
        var sources = new List<AttackSource>();
        foreach (var candidate in candidates)
            if (approaches.Approach(candidate, target, candidate == lead ? intervening : null) is { } source) sources.Add(source);
        if (sources.Count == 0) return null;
        int deadline = sources.Min(s => s.Days) + ReinforcementWindow;
        defense = battlefield.Defense(target, deadline);
        if (support.Total > 0) support = battlefield.Committed(target, deadline);
        if (support.Own > 0 && support.Own >= Math.Max(defense, demand)) return null;
        if (!build && sources.Sum(s => s.Origin.Potential) + support.Total < policy.MinimumWave(defense)) return null;
        return new(target, lead, regions, sources, support, defense, policy, directed);
    }

    internal bool ExecuteAssault(Assault assault, AiGroup group, Reserves? reserves = null)
    {
        var (target, lead, regions, sources, support, defense, policy, directed) = assault;
        var ready = sources.Select(s => s.Origin).ToArray();
        if (!Strength(target, ready.Length == 0 ? [lead] : ready, group, defense, support.Total, policy, preview: false))
            return false;
        // Switching to construction consumes this plan, including an empty or rejected command.
        if (orders.More && (ready.Length == 0 || ready.Contains(lead)) &&
            construction.AlternateConstructionRegion(lead.Place, regions) is int region)
            return orders.Send(construction.Plan(lead, group, region));
        if (!orders.More || sources.Count == 0) return false;
        long baseDemand = estimates.Demand(target);
        long demand = baseDemand * (target.Soldiers == 0 ? 200 : policy.DemandPercent) / 100;
        long relief = 0;
        if (support.Total == 0 && target.Soldiers > 0)
            (demand, relief) = estimates.OpeningDemand(target, sources, policy, baseDemand, defense);
        return waves.LaunchWave(assault, demand - support.Own, relief, reserves);
    }
}
